using System.Drawing;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>Snapshot of hand control for status displays.</summary>
public sealed record HandControlStatus(bool Running, HandControlState State, double FoundPercent, double FramesPerSecond, double ProcessMs, bool Calibrating);

/// <summary>
/// Hand control for the app (M9 E3): one <see cref="HandControlEngine"/> on a background task, calibration in a
/// <see cref="HandTargetWindow"/> on the target area, statistics per second. The Eye camera socket is open only
/// while it runs; <see cref="StopAsync"/> closes it. Starts with a calibration when no usable one is saved.
/// </summary>
public sealed class HandControlService(HandCalibrationStore? store = null) : IAsyncDisposable
{
    private readonly HandCalibrationStore _store = store ?? new HandCalibrationStore();
    private readonly object _gate = new();
    private HandControlEngine? _engine;
    private CancellationTokenSource? _cts;
    private Task? _run;
    private Rectangle _area;
    private HandTargetWindow? _window;
    private HandCalibrationRun? _calibration;
    private HandCalibration? _calibrationToUse;
    private const string NoCameraText = "Waiting for the XREAL Eye camera picture - is the Eye attached and the glasses' Gesture Control off? The dots start as soon as the picture arrives. Esc cancels.";
    private volatile bool _sawCamera;
    private volatile bool _cancelCalibration;
    private bool _closingWindow;
    private bool _buttonDown;
    private ClickMode _click = ClickMode.Both;

    // statistics, written on the engine thread
    private long _windowStart = Environment.TickCount64;
    private int _frames;
    private int _found;
    private volatile HandControlStatus _status = new(false, HandControlState.Starting, 0, 0, 0, false);

    /// <summary>Messages for the user (calibration progress, camera lost); raised on any thread.</summary>
    public event Action<string>? Message;

    /// <summary>Raised on any thread when hand control stops by itself (error) or by <see cref="StopAsync"/>.</summary>
    public event Action? Stopped;

    public bool IsRunning => _run is { IsCompleted: false };

    public HandControlStatus Status => _status with { Running = IsRunning };

    /// <summary>The saved calibration when it is good enough to use.</summary>
    public HandCalibrationStore.Saved? SavedCalibration => HandCalibrationRun.LoadUsable(_store, HandCamera.FrameSize(_camera));

    private HandCameraKind _camera = HandCameraKind.Colour;

    /// <summary>How clicks are made (calibration uses dwell only while it runs).</summary>
    public ClickMode Click
    {
        get => _click;
        set
        {
            _click = value;
            if (_engine is { } engine && _calibration is not { Active: true })
            {
                engine.Click = value;
            }
        }
    }

    /// <summary>Starts hand control on <paramref name="targetArea"/> (virtual-desktop pixels).</summary>
    /// <exception cref="InvalidOperationException">The hand models are missing or it already runs.</exception>
    public void Start(Rectangle targetArea, bool calibrate, HandCameraKind camera = HandCameraKind.Colour)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("Hand control already runs.");
        }

        string models = HandModels.Find() is { } found && HandTracker.ModelsExist(found)
            ? found
            : throw new InvalidOperationException("Hand models not found (run tools\\Convert-HandModels.ps1, or set XREALSCREEN_HAND_MODELS).");
        _camera = camera;
        var saved = SavedCalibration;
        _area = targetArea;
        _calibrationToUse = saved?.Calibration;
        var engine = new HandControlEngine(new HandControlOptions
        {
            ModelDirectory = models,
            TargetArea = targetArea,
            Calibration = saved?.Calibration,
            PointerOptions = new HandPointerOptions { Click = _click },
            Camera = camera,
        });
        engine.FrameProcessed += OnFrame;
        _engine = engine;
        _sawCamera = false;
        _status = new(true, HandControlState.Starting, 0, 0, 0, false);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _run = Task.Run(() => RunAsync(engine, token), CancellationToken.None);
        if (calibrate || saved is null)
        {
            Calibrate();
        }
    }

    /// <summary>Shows the calibration dots on the target area; hand control sends nothing until it is done or cancelled (Esc).</summary>
    public void Calibrate()
    {
        if (!IsRunning || _engine is not { } engine)
        {
            return;
        }

        lock (_gate)
        {
            if (_window is null)
            {
                _closingWindow = false;
                _window = HandTargetWindow.Open(_area, OnWindowClosed);
                _calibration = new HandCalibrationRun(_window, _store, HandCamera.FrameSize(_camera));
                _calibration.PointTaken += n => Message?.Invoke($"Calibration point {n} of {HandCalibrationRun.Targets.Length}");
            }
        }

        engine.OutputEnabled = false;
        engine.Click = ClickMode.Dwell;
        engine.Calibration = DefaultMapping();

        // show the first dot now, not on the next frame: without a camera picture no frame comes (user, 2026-11-28)
        lock (_gate)
        {
            _calibration?.Begin(_sawCamera ? null : NoCameraText);
        }
        Message?.Invoke($"Calibrating on {_area.Width}×{_area.Height} at {_area.X},{_area.Y} (window {_window?.ScreenBounds}): point at each green dot in the glasses and hold still until the ring fills. Esc cancels.");
    }

    public async Task StopAsync()
    {
        if (_cts is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (_run is { } run)
        {
            await run.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task RunAsync(HandControlEngine engine, CancellationToken token)
    {
        try
        {
            await engine.RunAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            Message?.Invoke($"Hand control stopped: {ex.Message}");
        }
        finally
        {
            CloseWindow();
            _engine = null;
            _cts?.Dispose();
            _cts = null;
            _status = _status with { Running = false };
            Stopped?.Invoke();
        }
    }

    private void OnFrame(HandControlFrame frame)
    {
        var engine = _engine;
        if (frame.State == HandControlState.Reconnecting)
        {
            Message?.Invoke(_sawCamera
                ? "Camera stream lost; reconnecting (is the XREAL Eye attached and the glasses awake?)."
                : "No picture from the XREAL Eye yet; retrying. Is the Eye attached, and the glasses' Gesture Control off?");
        }

        if (frame.Camera is not null && !_sawCamera)
        {
            _sawCamera = true;
            lock (_gate)
            {
                _calibration?.ShowCurrentDot(); // replaces the "waiting for the camera" text
            }
        }

        if (_cancelCalibration)
        {
            _cancelCalibration = false;
            lock (_gate)
            {
                _calibration?.Cancel();
            }

            RestoreOutput(engine, _calibrationToUse);
            Message?.Invoke("Calibration cancelled.");
        }

        _buttonDown = frame.Output.Action switch { PointerAction.ButtonDown => true, PointerAction.ButtonUp => false, _ => _buttonDown && frame.Hand is not null };
        if (_window is { } window)
        {
            window.SetHandPoint(frame.ScreenPoint is { } sp ? new Point(sp.X - _area.X, sp.Y - _area.Y) : null, frame.Output.DwellProgress, frame.Output.ClickWait, frame.Output.DwellNeedsMove);
            window.SetHand(frame.Camera, frame.Hand, frame.Hand?.PinchRatio ?? float.NaN, _buttonDown, engine?.Calibration); // camera inset + skeleton
        }
        HandCalibrationOutcome? outcome;
        lock (_gate)
        {
            outcome = _calibration is { Active: true } run ? run.OnFrame(frame) : null;
        }

        if (outcome is not null)
        {
            Message?.Invoke(outcome.Message);
            if (outcome.Accepted)
            {
                _calibrationToUse = outcome.Calibration;
                RestoreOutput(engine, outcome.Calibration);
                CloseWindow();
            }
        }

        if (frame.Camera is not null)
        {
            _frames++;
            _found += frame.Hand is null ? 0 : 1;
        }

        long now = Environment.TickCount64;
        double seconds = (now - _windowStart) / 1000.0;
        if (seconds >= 1)
        {
            _status = new(true, frame.State, 100.0 * _found / Math.Max(1, _frames), _frames / seconds, frame.ProcessMs, _calibration?.Active == true);
            _frames = _found = 0;
            _windowStart = now;
        }
        else if (_status.State != frame.State)
        {
            _status = _status with { State = frame.State, Calibrating = _calibration?.Active == true };
        }
    }

    private void RestoreOutput(HandControlEngine? engine, HandCalibration? calibration)
    {
        if (engine is null)
        {
            return;
        }

        engine.Calibration = calibration ?? DefaultMapping();
        engine.Click = _click;
        engine.OutputEnabled = true;
    }

    private HandCalibration DefaultMapping()
    {
        var size = HandCamera.FrameSize(_camera);
        return HandCalibration.Default(size.Width, size.Height);
    }

    private void OnWindowClosed()
    {
        lock (_gate)
        {
            bool byUser = !_closingWindow;
            _window = null;
            if (byUser && _calibration is { Active: true })
            {
                _cancelCalibration = true; // Esc: the engine thread restores the output
            }
        }
    }

    private void CloseWindow()
    {
        HandTargetWindow? window;
        lock (_gate)
        {
            window = _window;
            _closingWindow = true;
            _window = null;
        }

        window?.Dispose();
    }
}
