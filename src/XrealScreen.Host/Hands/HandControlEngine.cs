using System.Diagnostics;
using System.Drawing;
using XrealScreen.Device.XrealOne;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

public enum HandControlState
{
    /// <summary>Connecting to the Eye camera.</summary>
    Starting,

    /// <summary>No hand in view.</summary>
    NoHand,

    /// <summary>The hand moves the pointer.</summary>
    Active,

    /// <summary>The real mouse or keyboard was used recently; hand control waits.</summary>
    PausedByRealInput,

    /// <summary>Tracking runs but nothing is sent (calibration, preview).</summary>
    OutputOff,

    /// <summary>The camera stream failed (glasses asleep, network not ready); retrying after <see cref="HandControlOptions.RetryDelay"/>.</summary>
    Reconnecting,
}

/// <summary>One processed camera frame, for status displays, previews and calibration.</summary>
/// <param name="Hand">The hand that moves the pointer (the first of <see cref="Hands"/>).</param>
public sealed record HandControlFrame(HandControlState State, HandResult? Hand, PointerFrame Output, Point? ScreenPoint, double ProcessMs, EyeFrame? Camera)
{
    /// <summary>Every tracked hand, pointer hand first (more than one only when <see cref="HandControlEngine.MaxHands"/> is 2).</summary>
    public IReadOnlyList<HandResult> Hands { get; init; } = Hand is null ? [] : [Hand];

    /// <summary>Where the tracker's time went in this frame (blur, palm search, landmarks).</summary>
    public HandTiming Timing { get; init; }
}

public sealed record HandControlOptions
{
    public required string ModelDirectory { get; init; }

    /// <summary>Screen area the hand covers (virtual-desktop pixels), e.g. the glasses monitor.</summary>
    public required Rectangle TargetArea { get; init; }

    /// <summary>Null = <see cref="HandCalibration.Default"/> for the camera size.</summary>
    public HandCalibration? Calibration { get; init; }

    public OneEndpoints Endpoints { get; init; } = OneEndpoints.Default;

    /// <summary>Which Eye picture to use (colour by default: the grayscale feed is silent on firmware 2.1.0).</summary>
    public HandCameraKind Camera { get; init; } = HandCameraKind.Colour;

    /// <summary>How long hand control waits after real mouse/keyboard input.</summary>
    public TimeSpan PauseAfterRealInput { get; init; } = TimeSpan.FromSeconds(2);

    public HandPointerOptions PointerOptions { get; init; } = new();

    /// <summary>Wait between camera reconnects (E3 test 2026-11-01: the first connect can time out while the glasses wake).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Hand control (ADR-0016, M9 E3): Eye camera → <see cref="HandTracker"/> → <see cref="HandPointer"/> → pointer input.
/// The camera socket is open only while <see cref="RunAsync"/> runs; stop it to turn hand control off.
/// A failed camera stream is reopened until <see cref="RunAsync"/> is cancelled.
/// </summary>
public sealed class HandControlEngine(HandControlOptions options, IPointerOutput? output = null)
{
    private readonly IPointerOutput _output = output ?? SendInputPointer.Instance;
    private readonly System.Runtime.CompilerServices.StrongBox<long> _skipped = new();
    private Point? _lastSent;
    private bool _buttonDown;

    /// <summary>Raised for every camera frame (on the engine's thread; keep handlers short). <see cref="HandControlFrame.Camera"/> is only valid during the call.</summary>
    public event Action<HandControlFrame>? FrameProcessed;

    /// <summary>False = track only, send nothing (calibration). Turning it off releases a held button.</summary>
    public bool OutputEnabled { get; set; } = true;

    public HandCalibration? Calibration { get; set; } = options.Calibration;

    /// <summary>How clicks are made; can change while running (calibration uses dwell only).</summary>
    public ClickMode Click { get; set; } = options.PointerOptions.Click;

    /// <summary>True when the hand models run on the graphics card (known once <see cref="RunAsync"/> has started).</summary>
    public bool OnGpu { get; private set; }

    /// <summary>Why the graphics card is not used (null when it is, or before the start).</summary>
    public string? GpuError { get; private set; }

    /// <summary>Camera frames skipped since the start because tracking was still busy with an earlier one.</summary>
    public long SkippedFrames => Interlocked.Read(ref _skipped.Value);

    /// <summary>Hands to track, 1 or 2; the first one moves the pointer. Can change while running (hand outlines need 2).</summary>
    public int MaxHands { get; set; } = 1;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var tracker = new HandTracker(new HandTrackerOptions { ModelDirectory = options.ModelDirectory });
        OnGpu = tracker.OnGpu;
        GpuError = tracker.GpuError;
        HandPointer? pointer = null;
        int pointerTrack = 0;
        FrameProcessed?.Invoke(new HandControlFrame(HandControlState.Starting, null, default, null, 0, null));
        try
        {
            while (true)
            {
                try
                {
                    // newest frame only: a slow frame must not make the hand lag behind for seconds
                    await foreach (var frame in HandCamera.LatestAsync(HandCamera.ReadAsync(options.Camera, options.Endpoints, cancellationToken), _skipped, cancellationToken).ConfigureAwait(false))
                    {
                        using (frame)
                        {
                            long t0 = Stopwatch.GetTimestamp();
                            tracker.MaxHands = MaxHands;
                            var hands = tracker.ProcessHands(frame.Pixels, frame.Width, frame.Height, frame.Stride, frame.TimestampNs);
                            var hand = hands.Count > 0 ? hands[0] : null;
                            pointer ??= new HandPointer(Calibration ?? HandCalibration.Default(frame.Width, frame.Height), options.PointerOptions);
                            if (Calibration is { } c && !ReferenceEquals(pointer.Calibration, c))
                            {
                                pointer.Calibration = c;
                            }

                            pointer.Click = Click;

                            // the other hand took over as the first one: one frame without a hand, so the pointer
                            // restarts its filters (and lets go of a held button) instead of jumping across the screen
                            bool switched = hand is not null && pointerTrack != 0 && hand.TrackId != pointerTrack;
                            pointerTrack = hand?.TrackId ?? 0;
                            // a weak hand (turned on its side) is still tracked and drawn, but must not move or click
                            var p = switched
                                ? pointer.Update(null, frame.TimestampNs / 1e9)
                                : pointer.Update(hand, frame.TimestampNs / 1e9, hold: hand is { Weak: true });
                            var (state, screen) = Send(p);
                            FrameProcessed?.Invoke(new HandControlFrame(state, hand, p, screen, Stopwatch.GetElapsedTime(t0).TotalMilliseconds, frame) { Hands = hands, Timing = tracker.LastTiming });
                        }
                    }
                }
                catch (IOException) when (!cancellationToken.IsCancellationRequested)
                {
                }

                // stream ended or failed: start over with a fresh hand and pointer state
                cancellationToken.ThrowIfCancellationRequested();
                ReleaseButton();
                tracker.Reset();
                pointer?.Reset();
                pointerTrack = 0;
                FrameProcessed?.Invoke(new HandControlFrame(HandControlState.Reconnecting, null, default, null, 0, null));
                await Task.Delay(options.RetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseButton();
        }
    }

    private (HandControlState State, Point? Screen) Send(PointerFrame p)
    {
        var area = options.TargetArea;
        Point? screen = p.HasPointer
            ? new Point(area.X + (int)Math.Round(p.U * (area.Width - 1)), area.Y + (int)Math.Round(p.V * (area.Height - 1)))
            : null;
        if (!OutputEnabled)
        {
            ReleaseButton();
            return (HandControlState.OutputOff, screen);
        }

        if (RealInputMonitor.MillisecondsSinceRealInput() is { } ms && ms < options.PauseAfterRealInput.TotalMilliseconds)
        {
            ReleaseButton();
            return (HandControlState.PausedByRealInput, screen);
        }

        if (screen is { } s && s != _lastSent)
        {
            _output.MoveTo(s.X, s.Y);
            _lastSent = s;
        }

        if (p.Action == PointerAction.ButtonDown && !_buttonDown)
        {
            _buttonDown = _output.LeftButton(true);
        }
        else if (p.Action == PointerAction.ButtonUp)
        {
            ReleaseButton();
        }

        _output.Wheel(p.ScrollNotches);
        return (screen is null ? HandControlState.NoHand : HandControlState.Active, screen);
    }

    private void ReleaseButton()
    {
        if (_buttonDown)
        {
            _output.LeftButton(false);
            _buttonDown = false;
        }
    }
}
