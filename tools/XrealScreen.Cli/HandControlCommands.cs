using System.CommandLine;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using XrealScreen.Display;
using XrealScreen.Host.Hands;
using XrealScreen.Sdk;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Cli;

/// <summary>`xrs hands control` and `xrs hands targets` (M9 E3): hand control with calibration and the 40 px target check.</summary>
internal static class HandControlCommands
{
    private const int VkControl = 0x11;
    private const int VkAlt = 0x12;
    private const int VkJ = 0x4A;
    private const int VkEscape = 0x1B;

    public static Command CreateControl()
    {
        var calibrate = new Option<bool>("--calibrate") { Description = "Calibrate first (5 dots on the glasses; point at each and hold still). Saved for next time." };
        var seconds = new Option<double>("--seconds") { Description = "How long to run (0 = until Ctrl+C).", DefaultValueFactory = _ => 0 };
        var models = HandsCommands.ModelsOption();
        var log = LogOption();
        var click = ClickOption();
        var camera = CameraOption();
        var command = new Command("control", "Hand control: the hand moves the pointer on the glasses; click by pinching or holding still (dwell); pinch-hold = drag, thumb+middle pinch moved up/down = scroll. Ctrl+Alt+J pauses.") { calibrate, seconds, models, log, click, camera };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(models), parse.GetValue(calibrate), parse.GetValue(seconds), targets: 0, targetSize: 0, parse.GetValue(log), parse.GetValue(click), waitGo: false, parse.GetValue(camera), ct));
        return command;
    }

    public static Command CreateTargets()
    {
        var count = new Option<int>("--count") { Description = "Targets to hit.", DefaultValueFactory = _ => 10 };
        var size = new Option<int>("--size") { Description = "Target diameter in pixels (E3 check: 40).", DefaultValueFactory = _ => 40 };
        var calibrate = new Option<bool>("--calibrate") { Description = "Calibrate first (always done when no calibration is saved)." };
        var models = HandsCommands.ModelsOption();
        var log = LogOption();
        var click = ClickOption();
        var waitGo = new Option<bool>("--wait-go")
        {
            Description = "Wait for a line on stdin before calibration and before the first target (a spoken guide sends it when its instructions end).",
        };
        var camera = CameraOption();
        var command = new Command("targets", "E3 check: click targets on the glasses with hand control; reports hits, misses and time.") { count, size, calibrate, models, log, click, waitGo, camera };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(models), parse.GetValue(calibrate), 0, parse.GetValue(count), parse.GetValue(size), parse.GetValue(log), parse.GetValue(click), parse.GetValue(waitGo), parse.GetValue(camera), ct));
        return command;
    }

    private static Option<HandCameraKind> CameraOption() => new("--camera")
    {
        Description = "Colour (HEVC 1280×720, 30 fps; works on firmware 2.1.0) or Grayscale (504×378, 15 fps; silent on 2.1.0).",
        DefaultValueFactory = _ => HandCameraKind.Colour,
    };

    private static Option<ClickMode> ClickOption() => new("--click")
    {
        Description = "How to click: Pinch, Dwell (hold the pointer still 1.2 s) or Both.",
        DefaultValueFactory = _ => ClickMode.Both,
    };

    private static Option<string> LogOption() => new("--log")
    {
        Description = "Write one CSV line per frame (state, pinch ratio 2D/3D, pointer; numbers only, no image).",
    };

    private static async Task<int> RunAsync(string? modelsOption, bool calibrate, double seconds, int targets, int targetSize, string? logPath, ClickMode click, bool waitGo, HandCameraKind camera, CancellationToken ct)
    {
        string? models = HandsCommands.ResolveModels(modelsOption);
        if (models is null || !HandTracker.ModelsExist(models))
        {
            Console.WriteLine("Hand models not found. Run .\\tools\\Convert-HandModels.ps1 (or pass --models).");
            return 2;
        }

        var glasses = GlassesDisplayLocator.FindGlasses(new CcdDisplayTopology().GetActiveMonitors());
        var area = glasses is null
            ? System.Windows.Forms.Screen.PrimaryScreen!.Bounds
            : new Rectangle(glasses.X, glasses.Y, glasses.Resolution.Width, glasses.Resolution.Height);
        Console.WriteLine(glasses is null ? $"Glasses monitor not found; using the primary monitor {area}." : $"Target area: glasses monitor {area}.");

        var store = new HandCalibrationStore();
        var saved = HandCalibrationRun.LoadUsable(store, HandCamera.FrameSize(camera));
        if (saved is null && store.Load() is { } poor)
        {
            Console.WriteLine(poor.CameraWidth != HandCamera.FrameSize(camera).Width
                ? $"Saved calibration is for the {poor.CameraWidth}×{poor.CameraHeight} camera, not this one; using the default mapping."
                : $"Saved calibration ignored (error {poor.RmsError:F3}); using the default mapping.");
        }

        bool calibrateFirst = calibrate || (targets > 0 && saved is null);
        var session = new Session(targets, targetSize) { Calibrating = calibrateFirst };
        Console.WriteLine(saved is null ? "No saved calibration." : $"Calibration from {saved.Created:yyyy-MM-dd HH:mm} (error {saved.RmsError:F3}).");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (seconds > 0)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        }

        // while calibrating, the ring follows the default mapping, never an old calibration
        var engine = new HandControlEngine(new HandControlOptions
        {
            ModelDirectory = models,
            TargetArea = area,
            Calibration = session.Calibrating ? HandCalibration.Default(HandCamera.FrameSize(camera).Width, HandCamera.FrameSize(camera).Height) : saved?.Calibration,
            PointerOptions = new HandPointerOptions { Click = click },
            Camera = camera,
        })
        {
            OutputEnabled = !session.Calibrating,

            // a relaxed hand reads close to "pinched" (E3 test 2026-11-01: 7 of 8 calibrations spoiled by stray pinches); dwell only
            Click = session.Calibrating ? ClickMode.Dwell : click,
        };
        using var window = session.Calibrating || targets > 0 ? HandTargetWindow.Open(area, cts.Cancel) : null;
        session.Window = window;
        var calibration = new HandCalibrationRun(window, store, HandCamera.FrameSize(camera));
        calibration.PointTaken += n => Console.WriteLine($"  calibration point {n} of {HandCalibrationRun.Targets.Length}");
        session.Calibration = calibration;

        // --wait-go: each start waits for a line on stdin, so nothing starts while instructions are still spoken (user, E3 test 2026-11-01)
        using var go = new SemaphoreSlim(0);
        if (waitGo)
        {
            _ = Task.Run(
                () =>
                {
                    try
                    {
                        while (Console.In.ReadLine() is not null)
                        {
                            go.Release();
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // the run ended while stdin was still open
                    }
                },
                CancellationToken.None);
        }

        async Task<bool> WaitForGoAsync(string text)
        {
            if (!waitGo)
            {
                return true;
            }

            window?.ShowTarget(null, null, 0, Color.Orange);
            window?.SetText(text);
            Console.WriteLine("Waiting for go (a line on stdin).");
            try
            {
                await go.WaitAsync(cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        async Task StartTargetsAsync()
        {
            if (await WaitForGoAsync("Listen to the instructions - the targets start after them.").ConfigureAwait(false))
            {
                engine.Click = click;
                engine.OutputEnabled = true;
                session.NextTarget();
            }
        }

        async Task StartAsync()
        {
            if (calibrateFirst)
            {
                session.Calibrating = false;
                if (await WaitForGoAsync("Listen to the instructions - calibration starts after them.").ConfigureAwait(false))
                {
                    session.Calibrating = true;
                    calibration.Begin();
                    Console.WriteLine("Calibrating: point at each green dot on the glasses and hold still until the ring fills.");
                }
            }
            else if (targets > 0)
            {
                engine.OutputEnabled = false;
                await StartTargetsAsync().ConfigureAwait(false);
            }
        }

        if (window is not null && targets > 0)
        {
            window.Clicked += (p, hit, distance) => session.OnClick(p, hit, distance, cts);
        }

        long lastPrint = 0, frames = 0, found = 0;
        bool buttonDown = false;
        using var csv = logPath is null ? null : new StreamWriter(logPath);
        csv?.WriteLine("unixSeconds,deviceSeconds,state,found,pinch2d,pinch3d,presence,action,u,v,screenX,screenY");
        var clock = Stopwatch.StartNew();
        engine.FrameProcessed += f =>
        {
            if (f.State == HandControlState.Reconnecting)
            {
                Console.WriteLine("Camera stream lost; reconnecting (is the XREAL Eye attached and the glasses awake?).");
                return;
            }

            frames++;
            found += f.Hand is null ? 0 : 1;
            buttonDown = f.Output.Action switch { PointerAction.ButtonDown => true, PointerAction.ButtonUp => false, _ => buttonDown && f.Hand is not null };
            window?.SetHandPoint(f.ScreenPoint is { } sp ? new Point(sp.X - area.X, sp.Y - area.Y) : null, f.Output.DwellProgress, f.Output.ClickWait, f.Output.DwellNeedsMove);
            window?.SetHand(f.Camera, f.Hand, f.Hand?.PinchRatio ?? float.NaN, buttonDown, engine.Calibration);
            csv?.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0:F3},{(f.Hand?.TimestampNs ?? 0) / 1e9:F3},{f.State},{(f.Hand is null ? 0 : 1)},{f.Hand?.PinchRatio ?? float.NaN:F3},{f.Hand?.PinchRatio3D ?? float.NaN:F3},{f.Hand?.Presence ?? 0:F2},{f.Output.Action},{f.Output.U:F4},{f.Output.V:F4},{f.ScreenPoint?.X},{f.ScreenPoint?.Y}"));
            if (session.Calibrating && calibration.OnFrame(f) is { } outcome)
            {
                Console.WriteLine(outcome.Accepted ? $"{outcome.Message} Saved to {store.Path}." : outcome.Message);
                if (!outcome.Accepted)
                {
                    return;
                }

                session.Calibrating = false;
                engine.Calibration = outcome.Calibration;
                if (targets > 0)
                {
                    _ = StartTargetsAsync();
                }
                else
                {
                    window?.Dispose();
                    engine.Click = click;
                    engine.OutputEnabled = true;
                }
            }

            if (clock.ElapsedMilliseconds - lastPrint >= 1000)
            {
                lastPrint = clock.ElapsedMilliseconds;
                Console.WriteLine($"  {clock.Elapsed.TotalSeconds,6:F1} s  {f.State,-17}  found {100.0 * found / Math.Max(1, frames),5:F1} %  {f.ProcessMs,4:F1} ms  pointer {(f.ScreenPoint is { } p ? $"{p.X},{p.Y}" : "-")}");
                frames = found = 0;
            }
        };

        var hotkeys = PollHotkeyAsync(engine, session, cts, cts.Token);
        var start = StartAsync();
        Console.WriteLine("Hand control running. Ctrl+Alt+J pauses/resumes, Ctrl+C (or Esc in the target window) stops.");
        int exit = 0;
        try
        {
            await engine.RunAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Camera stream ended: {ex.Message}. Is the XREAL Eye attached?");
            exit = 3;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        await hotkeys.ConfigureAwait(false);
        await start.ConfigureAwait(false);
        if (targets > 0 && exit == 0)
        {
            Console.WriteLine(session.Result());
            exit = session.Hits >= targets && session.Misses <= 1 ? 0 : 4;
        }

        return exit;
    }

    private static async Task PollHotkeyAsync(HandControlEngine engine, Session session, CancellationTokenSource stop, CancellationToken ct)
    {
        bool wasDown = false;
        while (!ct.IsCancellationRequested)
        {
            // Esc stops from anywhere: the target window does not always have focus (user, E3 test 2026-11-01)
            if (MouseInjector.IsKeyDown(VkEscape))
            {
                Console.WriteLine("Esc: stopping.");
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }

            bool down = MouseInjector.IsKeyDown(VkControl) && MouseInjector.IsKeyDown(VkAlt) && MouseInjector.IsKeyDown(VkJ);
            if (down && !wasDown && !session.Calibrating)
            {
                engine.OutputEnabled = !engine.OutputEnabled;
                Console.WriteLine(engine.OutputEnabled ? "Hand control ON (Ctrl+Alt+J)" : "Hand control OFF (Ctrl+Alt+J)");
            }

            wasDown = down;
            try
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Calibration and target-test state shared by the engine thread and the window thread.</summary>
    private sealed class Session(int targets, int targetSize)
    {
        private readonly object _gate = new();
        private readonly Random _random = new(7);
        private readonly Stopwatch _targetClock = new();
        private readonly List<double> _times = [];

        public volatile bool Calibrating;

        public HandTargetWindow? Window { get; set; }

        public HandCalibrationRun? Calibration { get; set; }

        public int Hits { get; private set; }

        public int Misses { get; private set; }

        public void NextTarget()
        {
            lock (_gate)
            {
                Window?.ShowTarget(0.1 + 0.8 * _random.NextDouble(), 0.2 + 0.7 * _random.NextDouble(), targetSize, Color.Orange);
                Window?.SetText(Status());
                _targetClock.Restart();
            }
        }

        public void OnClick(Point at, bool hit, double distance, CancellationTokenSource stop)
        {
            if (Calibrating)
            {
                return;
            }

            lock (_gate)
            {
                if (!hit)
                {
                    Misses++;
                    Console.WriteLine($"  miss {Misses}: {distance:F0} px from the target centre (at {at.X},{at.Y}, {_targetClock.Elapsed.TotalSeconds:F1} s)");
                    Window?.SetText(Status());
                    return;
                }

                Hits++;
                _times.Add(_targetClock.Elapsed.TotalSeconds);
                Console.WriteLine($"  hit {Hits}/{targets} after {_times[^1]:F1} s ({distance:F0} px from the centre)");
            }

            if (Hits >= targets)
            {
                Window?.ShowTarget(null, null, 0, Color.Orange);
                Window?.SetText($"Done: {Hits} hits, {Misses} misses. Closing...");
                stop.CancelAfter(TimeSpan.FromSeconds(2));
                return;
            }

            NextTarget();
        }

        public string Result() =>
            $"RESULT: {Hits} of {targets} targets hit, {Misses} misses" +
            (_times.Count > 0 ? $", median {_times.Order().ElementAt(_times.Count / 2):F1} s per target" : "") + $" (target {targetSize} px).";

        private string Status() => $"Target {Hits + 1} of {targets}: point at the orange dot, then pinch or hold still.   Hits {Hits}, misses {Misses}.   Esc stops.";
    }
}
