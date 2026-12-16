using System.Drawing;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>Snapshot of hand control for status displays.</summary>
/// <param name="ProcessMs">Average time per camera frame over the last second (tracking + pointer).</param>
/// <param name="Split">Average split of <paramref name="ProcessMs"/>: picture blur, palm search (finding a hand), landmarks (following the hands).</param>
/// <param name="SlowestMs">Slowest frame of the last second.</param>
/// <param name="WeakHands">Hands in view that the tracker is unsure of (kept for a moment, e.g. turned on their side).</param>
public sealed record HandControlStatus(bool Running, HandControlState State, double FoundPercent, double FramesPerSecond, double ProcessMs, bool Calibrating, int HandsInView = 0, double SkippedPerSecond = 0, bool OnGpu = false, HandTiming Split = default, double SlowestMs = 0, int WeakHands = 0);

/// <summary>
/// Hand control for the app (M9 E3): one <see cref="HandControlEngine"/> on a background task, calibration in a
/// <see cref="HandTargetWindow"/> on the target area, statistics per second. The Eye camera socket is open only
/// while it runs; <see cref="StopAsync"/> closes it. Starts with a calibration when no usable one is saved (unless
/// it only shows the hands). With <see cref="ShowHands"/> both hands are drawn as outlines in a <see cref="HandOverlay"/>.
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
    private HandOverlay? _overlay;
    private bool _showHands;
    private bool _movePointer = true;
    private readonly HandGestureFilter[] _gestures = [new(), new()];
    private readonly int[] _gestureTracks = new int[2];
    private readonly HandOutlineFader _fader = new();
    private readonly HandPinchSpot _pinchSpot = new();
    private (int Track, Point At) _lastPointer;

    // statistics, written on the engine thread
    private long _windowStart = Environment.TickCount64;
    private int _frames;
    private int _found;
    private long _lastSkipped;
    private double _msSum, _msMax, _blurSum, _palmSum, _landmarkSum;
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

    /// <summary>False when it was started to show the hands only: the pointer is never moved.</summary>
    public bool MovesPointer => _movePointer;

    /// <summary>
    /// Draws both hands as outlines in the target area (tracks two hands; the first one moves the pointer). Can change
    /// while running. Always on when started with <c>movePointer: false</c>.
    /// </summary>
    public bool ShowHands
    {
        get => _showHands;
        set
        {
            _showHands = value;
            if (IsRunning)
            {
                ApplyOverlay();
            }
        }
    }

    private bool OverlayWanted => _showHands || !_movePointer;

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
    /// <param name="movePointer">False = only show the hands as outlines (no pointer, no clicks, no calibration unless asked).</param>
    /// <exception cref="InvalidOperationException">The hand models are missing or it already runs.</exception>
    public void Start(Rectangle targetArea, bool calibrate, HandCameraKind camera = HandCameraKind.Colour, bool movePointer = true)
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
        _movePointer = movePointer;
        engine.OutputEnabled = movePointer;
        engine.MaxHands = OverlayWanted ? 2 : 1;
        _engine = engine;
        _sawCamera = false;
        _status = new(true, HandControlState.Starting, 0, 0, 0, false);
        _lastSkipped = 0;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _run = Task.Run(() => RunAsync(engine, token), CancellationToken.None);
        ApplyOverlay();
        if (calibrate || (saved is null && movePointer))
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
            CloseOverlay();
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
        if (frame.State == HandControlState.Starting && engine?.GpuError is { } gpuError)
        {
            Message?.Invoke($"Hand tracking runs on the CPU: the graphics card could not be used ({gpuError}).");
        }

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
        DrawHands(frame, engine);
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
            _msSum += frame.ProcessMs;
            _msMax = Math.Max(_msMax, frame.ProcessMs);
            _blurSum += frame.Timing.BlurMs;
            _palmSum += frame.Timing.PalmMs;
            _landmarkSum += frame.Timing.LandmarksMs;
        }

        long now = Environment.TickCount64;
        double seconds = (now - _windowStart) / 1000.0;
        if (seconds >= 1)
        {
            long skipped = engine?.SkippedFrames ?? 0;
            int n = Math.Max(1, _frames);
            _status = new(true, frame.State, 100.0 * _found / n, _frames / seconds, _msSum / n, _calibration?.Active == true, frame.Hands.Count,
                Math.Max(0, skipped - _lastSkipped) / seconds, engine?.OnGpu == true, new HandTiming(_blurSum / n, _palmSum / n, _landmarkSum / n), _msMax,
                frame.Hands.Count(h => h.Weak));
            _lastSkipped = skipped;
            _msSum = _msMax = _blurSum = _palmSum = _landmarkSum = 0;
            _frames = _found = 0;
            _windowStart = now;
        }
        else if (_status.State != frame.State)
        {
            _status = _status with { State = frame.State, Calibrating = _calibration?.Active == true, HandsInView = frame.Hands.Count, WeakHands = frame.Hands.Count(h => h.Weak) };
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
        engine.OutputEnabled = _movePointer;
    }

    /// <summary>Opens or closes the outline overlay to match <see cref="ShowHands"/> (on the calling thread).</summary>
    private void ApplyOverlay()
    {
        bool wanted = OverlayWanted && IsRunning;
        if (_engine is { } engine)
        {
            engine.MaxHands = wanted ? 2 : 1;
        }

        if (!wanted)
        {
            CloseOverlay();
            return;
        }

        lock (_gate)
        {
            if (_overlay is not null)
            {
                return;
            }
        }

        HandOverlay overlay;
        try
        {
            overlay = HandOverlay.Open(_area);
        }
        catch (InvalidOperationException ex)
        {
            Message?.Invoke(ex.Message);
            return;
        }

        lock (_gate)
        {
            if (_overlay is null)
            {
                _overlay = overlay;
                return;
            }
        }

        overlay.Dispose();
    }

    private void CloseOverlay()
    {
        HandOverlay? overlay;
        lock (_gate)
        {
            overlay = _overlay;
            _overlay = null;
        }

        overlay?.Dispose();
    }

    /// <summary>Engine thread: outlines for every tracked hand; none while the calibration window is up.</summary>
    private void DrawHands(HandControlFrame frame, HandControlEngine? engine)
    {
        HandOverlay? overlay;
        bool calibrating;
        lock (_gate)
        {
            overlay = _overlay;
            calibrating = _calibration is { Active: true } || _window is not null;
        }

        if (overlay is null || engine is null)
        {
            return;
        }

        if (calibrating)
        {
            _fader.Reset();
            overlay.Clear();
            return;
        }

        var calibration = engine.Calibration ?? DefaultMapping();
        float palm = HandOutline.DefaultPalmFraction * _area.Height;
        int count = Math.Min(frame.Hands.Count, _gestures.Length);
        var hands = new List<HandResult>(count);
        var states = new List<(HandGesture, bool)>(count);
        var spots = new List<(float X, float Y)>(count);
        for (int i = 0; i < count; i++)
        {
            var hand = frame.Hands[i];
            if (_gestureTracks[i] != hand.TrackId)
            {
                _gestureTracks[i] = hand.TrackId;
                _gestures[i].Reset();
            }

            var gesture = _gestures[i].Update(HandGestureClassifier.Classify(hand));
            hands.Add(hand);
            states.Add((gesture, i == 0 ? _buttonDown : gesture == HandGesture.Pinch));
            spots.Add(_pinchSpot.Locate(hand, gesture == HandGesture.Pinch));
        }

        // the first hand's pinch spot sits at the pointer (the ring is where the click lands); the other keeps its real
        // distance to it (same scale as the shapes). While the pointer hand is unsure the pointer holds still, and so
        // does the hand: placing it by the calibration made it jump away and back
        Point? pointerAt = frame.ScreenPoint;
        if (pointerAt is { } at && count > 0)
        {
            _lastPointer = (hands[0].TrackId, at);
        }
        else if (count > 0 && hands[0].Weak && hands[0].TrackId == _lastPointer.Track)
        {
            pointerAt = _lastPointer.At;
        }

        var outlines = HandOutline.BuildAll(hands, calibration, _area, pointerAt, states, palm, spots);
        var current = new List<(int, HandOutline)>(outlines.Count);
        for (int i = 0; i < outlines.Count; i++)
        {
            // a weak hand (turned on its side) is drawn at half strength; a lost one fades out (HandOutlineFader)
            current.Add((hands[i].TrackId, hands[i].Weak ? outlines[i] with { Opacity = HandOutlineFader.WeakOpacity } : outlines[i]));
        }

        overlay.Show(_fader.Update(current, Environment.TickCount64));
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
