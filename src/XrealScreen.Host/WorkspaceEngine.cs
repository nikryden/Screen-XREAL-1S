using System.Diagnostics;
using System.Numerics;
using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Tracking;
using XrealScreen.Core.Workspace;
using XrealScreen.Device.Simulated;
using XrealScreen.Device.XrealOne;
using XrealScreen.Display;
using XrealScreen.Display.VirtualDisplayRs;
using XrealScreen.Render;
using XrealScreen.Render.Capture;
using XrealScreen.Render.Presenter;
using XrealScreen.Render.Scene;

namespace XrealScreen.Host;

public enum WorkspaceState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Faulted,
}

/// <summary>Why the last session ended.</summary>
public enum WorkspaceStopReason
{
    None,
    UserStopped,
    Error,

    /// <summary>The glasses changed resolution (e.g. OSD UltraWide switched) or were disconnected.</summary>
    GlassesDisplayChanged,
}

/// <summary>Summary of a finished session.</summary>
public sealed record WorkspaceSummary(PresenterStats? Render, long CapturedFrames, long ImuSamples, HeadPose FinalPose, Vector3 GyroBias);

/// <summary>
/// One virtual-workspace session: virtual monitors → desktop order → refresh sync → capture →
/// head tracking → head-tracked panels on the glasses. Always restores the desktop on stop,
/// error or cancellation. Runs in the user session (ADR-0004). One session at a time.
/// </summary>
public sealed class WorkspaceEngine : IAsyncDisposable
{
    private static readonly TimeSpan TrackingRetryDelay = TimeSpan.FromSeconds(2);

    private readonly Lock _poseLock = new();
    private CancellationTokenSource? _stopCts;
    private Task? _runTask;
    private TaskCompletionSource? _running;
    private HeadTracker? _tracker;
    private PoseStabilizer? _stabilizer;
    // Straight ahead until the first IMU sample arrives (a default HeadPose has a zero quaternion).
    private HeadPose _latest = new(0, Quaternion.Identity, Quaternion.Identity, Vector3.Zero);
    private WorkspaceState _state = WorkspaceState.Stopped;
    private Action<float>? _setDistance;
    private float _tiltDegrees;

    /// <summary>Current screen tilt in degrees, + = screens higher (changes with Ctrl+Alt+PageUp/PageDown or <see cref="SetTilt"/>).</summary>
    public float TiltDegrees => Volatile.Read(ref _tiltDegrees);

    /// <summary>Raised when the screen tilt changes (any thread).</summary>
    public event EventHandler<float>? TiltChanged;

    /// <summary>Moves the screens up/down (App head tracking; ±<see cref="WorkspaceOptions.MaxTiltDegrees"/>); applies live while running.</summary>
    public void SetTilt(float degrees)
    {
        float clamped = Math.Clamp(MathF.Round(degrees, 1), -WorkspaceOptions.MaxTiltDegrees, WorkspaceOptions.MaxTiltDegrees);
        if (Volatile.Read(ref _tiltDegrees) == clamped)
        {
            return;
        }

        Volatile.Write(ref _tiltDegrees, clamped);
        if (_state == WorkspaceState.Running)
        {
            Info($"tilt {clamped:+0.#;-0.#;0}°");
        }

        TiltChanged?.Invoke(this, clamped);
    }

    /// <summary>Current viewing distance in metres (changes with Ctrl+Alt+Plus/Minus or <see cref="SetDistance"/>).</summary>
    public float DistanceMeters { get; private set; }

    /// <summary>Raised when the viewing distance changes (any thread).</summary>
    public event EventHandler<float>? DistanceChanged;

    /// <summary>Moves the screens closer/farther while running (0.5–4 m).</summary>
    public void SetDistance(float meters) => _setDistance?.Invoke(meters);

    public event EventHandler<WorkspaceState>? StateChanged;

    /// <summary>Progress/diagnostic messages (any thread).</summary>
    public event EventHandler<string>? Log;

    public WorkspaceState State => _state;

    public WorkspaceSummary? LastSummary { get; private set; }

    public WorkspaceStopReason LastStopReason { get; private set; }

    public Exception? LastError { get; private set; }

    /// <summary>Completes when the current session ends (Stop, Ctrl+Alt+Q, error).</summary>
    public Task Completion => _runTask ?? Task.CompletedTask;

    /// <summary>Latest head pose (thread-safe copy).</summary>
    public HeadPose CurrentPose
    {
        get
        {
            lock (_poseLock)
            {
                return _latest;
            }
        }
    }

    public void Recenter()
    {
        _tracker?.RequestRecenter();
        _stabilizer?.Reset();
    }

    private volatile string[] _screenNames = [];

    /// <summary>GDI names of the running session's virtual screens in screen order (empty for one not attached); empty when none run.</summary>
    public IReadOnlyList<string> VirtualScreenNames => _screenNames;

    private volatile bool _screensMoveWithHead;

    /// <summary>True while an App head tracking session runs (the screens move in the glasses picture as the head turns).</summary>
    public bool ScreensMoveWithHead => _screenNames.Length > 0 && _screensMoveWithHead;

    /// <summary>Ctrl+Alt+1…6: moves the active window onto virtual screen <paramref name="number"/> (1 = first).</summary>
    /// <returns>The moved window's title, or null when nothing was moved (no such screen, no movable window, elevated app).</returns>
    public string? MoveActiveWindowToScreen(int number)
    {
        var names = _screenNames;
        return names.Length == 0 ? null : DeskWindows.SendForegroundTo(ActiveMonitors(), names, number);
    }

    /// <summary>Ctrl+Alt+0: moves the mouse cursor to the centre of the middle virtual screen.</summary>
    public bool MoveCursorToGlasses()
    {
        var names = _screenNames;
        return names.Length > 0 && DeskWindows.CursorToGlasses(ActiveMonitors(), names);
    }

    private static IReadOnlyList<DisplayMonitor> ActiveMonitors()
    {
        try
        {
            return new CcdDisplayTopology().GetActiveMonitors();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return []; // display change in progress
        }
    }

    /// <summary>Starts a session; returns when the glasses show the workspace (or throws).</summary>
    public async Task StartAsync(WorkspaceOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_state is WorkspaceState.Starting or WorkspaceState.Running or WorkspaceState.Stopping)
        {
            throw new InvalidOperationException($"Workspace is {_state}.");
        }

        LastError = null;
        LastStopReason = WorkspaceStopReason.None;
        _stopCts = new CancellationTokenSource();
        _running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetState(WorkspaceState.Starting);
        _runTask = Task.Run(() => RunAsync(options, _stopCts.Token), CancellationToken.None);

        using var reg = cancellationToken.Register(() => _stopCts.Cancel());
        await Task.WhenAny(_running.Task, _runTask).ConfigureAwait(false);
        if (_state != WorkspaceState.Running)
        {
            await _runTask.ConfigureAwait(false); // wait for cleanup to finish
            if (LastError is { } error)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw(); // keeps the session's stack in crash.log
            }

            throw new OperationCanceledException("Workspace start was cancelled.");
        }
    }

    public async Task StopAsync()
    {
        if (_runTask is null)
        {
            return;
        }

        if (_stopCts is not null)
        {
            await _stopCts.CancelAsync().ConfigureAwait(false);
        }

        await _runTask.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stopCts?.Dispose();
    }

    private void SetState(WorkspaceState state)
    {
        _state = state;
        StateChanged?.Invoke(this, state);
    }

    private void Info(string message) => Log?.Invoke(this, message);

    private void RescueStrays(CcdDisplayTopology topology)
    {
        int rescued = DeskWindows.RescueStrays(topology.GetActiveMonitors());
        if (rescued > 0)
        {
            Info($"brought {rescued} off-screen window(s) back to the desk monitor");
        }
    }

    /// <summary>
    /// HMONITOR of a CCD monitor: by GDI device name, else by its centre point. The top-left point can belong
    /// to a neighbour while a new virtual monitor still shares its origin.
    /// </summary>
    private static IntPtr MonitorHandle(DisplayMonitor monitor)
    {
        IntPtr byName = MonitorCapture.MonitorForDevice(monitor.GdiDeviceName);
        return byName != IntPtr.Zero
            ? byName
            : MonitorCapture.MonitorAt(monitor.X + (monitor.Resolution.Width / 2), monitor.Y + (monitor.Resolution.Height / 2));
    }

    /// <summary>
    /// Starts capture of a virtual monitor. A brand-new indirect monitor can be in the topology before
    /// Windows.Graphics.Capture accepts its HMONITOR (E_INVALIDARG), so this retries for about five seconds.
    /// A size Windows has not used for that monitor before (e.g. Fill screens) seems to take longer [hypothesis, 2026-11-28].
    /// Idea from the fork nielsver/XrealScreen (commit 5be8426).
    /// </summary>
    private async Task<MonitorCapture> OpenCaptureAsync(GraphicsDevice gd, DisplayMonitor monitor, CancellationToken ct)
    {
        const int attempts = 12;
        for (int attempt = 1; ; attempt++)
        {
            IntPtr hmon = MonitorHandle(monitor);
            try
            {
                if (hmon != IntPtr.Zero)
                {
                    return new MonitorCapture(gd.Device, hmon);
                }

                if (attempt == attempts)
                {
                    throw new InvalidOperationException($"{monitor.GdiDeviceName} has no HMONITOR; capture not possible.");
                }

                Info($"capture {monitor.GdiDeviceName}: no HMONITOR yet (attempt {attempt})");
            }
            catch (ArgumentException ex) when (attempt < attempts)
            {
                Info($"capture {monitor.GdiDeviceName} not ready (attempt {attempt}): {ex.Message}");
            }

            await Task.Delay(400, ct).ConfigureAwait(false);
        }
    }

    private Task RunAsync(WorkspaceOptions o, CancellationToken stop) =>
        o.Kind == WorkspaceKind.GlassesAnchor ? RunAnchorAsync(o, stop) : RunTrackingAsync(o, stop);

    /// <summary>
    /// Glasses-anchor workspace (ADR-0010): the glasses hold their ultrawide image still (X1 chip);
    /// we split it into 1–3 virtual monitors drawn pixel-exact. No head tracking, no refresh changes.
    /// </summary>
    private async Task RunAnchorAsync(WorkspaceOptions o, CancellationToken stop)
    {
        GlassesPresenter.EnablePerMonitorDpi();
        var topology = new CcdDisplayTopology();
        var store = new LayoutSnapshotStore();
        using var provider = new VirtualDisplayRsProvider(topology);
        var captures = new List<MonitorCapture>();
        var virtuals = new List<VirtualDisplay>();
        long capturedFrames = 0;
        bool changedDesktop = false;
        try
        {
            var glasses = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors())
                ?? throw new InvalidOperationException("Glasses monitor not found. Connect the glasses and use an extended display.");
            var nativeMode = GlassesPictureSetup.Choose(glassesAnchor: true, topology.GetSupportedModes(glasses.GdiDeviceName)).Mode;
            if (nativeMode is null && !AnchorSplit.IsUltrawideSignal(glasses.Resolution))
            {
                throw new InvalidOperationException(
                    $"The glasses send {glasses.Resolution}. In the glasses menu set Spatial Screen → UltraWide Mode to 32:9, 21:9 or 16:18, and single-click X for Anchor mode.");
            }

            if (!store.Exists)
            {
                await store.SaveAsync(topology.CaptureLayout(), stop).ConfigureAwait(false);
            }

            changedDesktop = true;

            // Windows may run the glasses at a smaller mode (e.g. 2048×1080 in 32:9); the split needs the native one.
            if (nativeMode is { } native && !GlassesPictureSetup.IsCurrent(glasses, native))
            {
                Info(topology.TrySetMode(glasses.GdiDeviceName, native)
                    ? $"glasses: {glasses.Resolution} → {native.Resolution} @ {native.RefreshHz} Hz (native UltraWide mode; restored on stop)"
                    : $"glasses: Windows rejected {native.Resolution} @ {native.RefreshHz} Hz; staying at {glasses.Resolution}");
                await Task.Delay(1500, stop).ConfigureAwait(false);
                glasses = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors()) ?? glasses;
            }

            if (!AnchorSplit.IsUltrawideSignal(glasses.Resolution))
            {
                throw new InvalidOperationException($"The glasses run at {glasses.Resolution}, not an UltraWide mode; set it in Windows display settings or the glasses menu.");
            }
            var rects = AnchorSplit.Split(glasses.Resolution, o.ScreenCount, o.AnchorGapPixels, o.AnchorAspect);
            foreach (var rect in rects)
            {
                var vd = await provider.AddAsync(new Resolution(rect.Width, rect.Height), 60, stop).ConfigureAwait(false);
                virtuals.Add(vd);
                Info($"virtual screen {virtuals.Count}: {vd.Resolution} → {vd.GdiDeviceName ?? "(not attached)"}");
            }

            await PrepareDesktopAsync(o, topology, virtuals, glasses, stop).ConfigureAwait(false);
            _screenNames = virtuals.Select(v => v.GdiDeviceName ?? "").ToArray();
            _screensMoveWithHead = false;

            var monitors = topology.GetActiveMonitors();
            glasses = GlassesDisplayLocator.FindGlasses(monitors) ?? glasses;
            Info($"glasses: {glasses.Resolution} @ {glasses.RefreshHz} Hz — held still by the glasses (Anchor mode)");

            using var gd = GraphicsDevice.CreateForMonitor(MonitorHandle(glasses));
            using var scene = new WorkspaceScene(gd) { ClearColor = new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f) };

            // declared after the device and scene, so disposed before them: a capture must not copy a frame into a
            // disposed scene (NullReferenceException in ScreenSurface.Update on stop, user 2026-11-28)
            using var stopCaptures = new CaptureStopper(captures);
            await MonitorCapture.RequestBorderlessAsync().ConfigureAwait(false);
            for (int i = 0; i < virtuals.Count; i++)
            {
                var m = monitors.FirstOrDefault(x => x.GdiDeviceName == virtuals[i].GdiDeviceName);
                if (m is null)
                {
                    Info($"virtual screen {i + 1} not attached; skipped");
                    continue;
                }

                var surface = scene.AddFlatScreen(rects[i], glasses.Resolution.Width, glasses.Resolution.Height, m.Resolution.Width, m.Resolution.Height);
                var capture = await OpenCaptureAsync(gd, m, stop).ConfigureAwait(false);
                capture.FrameArrived += f =>
                {
                    surface.Update(f.Texture, f.Width, f.Height);
                    Interlocked.Increment(ref capturedFrames);
                };
                capture.Start();
                captures.Add(capture);
            }

            using var presenter = new GlassesPresenter(gd, scene, GlassesOptics.Xreal1S, static () => default, glasses.X, glasses.Y, glasses.Resolution.Width, glasses.Resolution.Height) { Flat = true };
            presenter.Start();
            Info($"running: {captures.Count} screen(s) in the glasses' own anchored image. Recenter: long-press X on the glasses. Ctrl+Alt+Q stops.");
            SetState(WorkspaceState.Running);
            _running?.TrySetResult();

            await WaitWhileRunningAsync(presenter, topology, glasses, stop).ConfigureAwait(false);

            SetState(WorkspaceState.Stopping);
            presenter.Stop();
            try
            {
                await presenter.Completion.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or System.Runtime.InteropServices.COMException)
            {
                Info($"render error: {ex.Message}");
            }

            LastSummary = new WorkspaceSummary(presenter.GetStats(), Interlocked.Read(ref capturedFrames), 0, default, Vector3.Zero);
            Info($"render: {presenter.GetStats()}");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Info("start cancelled");
        }
        catch (Exception ex)
        {
            // Never let a session failure escape to the caller (it crashed the app, [verified-hw]).
            LastError = ex;
            LastStopReason = WorkspaceStopReason.Error;
            Info($"error: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _screenNames = [];
            foreach (var c in captures)
            {
                c.Dispose();
            }

            if (changedDesktop)
            {
                await RestoreDesktopAsync(provider, topology, store, virtuals, []).ConfigureAwait(false);
            }

            SetState(LastError is null ? WorkspaceState.Stopped : WorkspaceState.Faulted);
            _running?.TrySetResult();
        }
    }

    private async Task RunTrackingAsync(WorkspaceOptions o, CancellationToken stop)
    {
        GlassesPresenter.EnablePerMonitorDpi();
        var topology = new CcdDisplayTopology();
        var store = new LayoutSnapshotStore();
        using var provider = new VirtualDisplayRsProvider(topology);
        var captures = new List<MonitorCapture>();
        var virtuals = new List<VirtualDisplay>();
        var desktopRestore = new List<(string Gdi, DisplayMode Mode)>();
        using var stopTracking = new CancellationTokenSource();
        Task trackingTask = Task.CompletedTask;
        long capturedFrames = 0;
        bool changedDesktop = false;

        try
        {
            var glasses = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors())
                ?? throw new InvalidOperationException("Glasses monitor not found. Connect the glasses and use an extended display.");

            var modes = topology.GetSupportedModes(glasses.GdiDeviceName).Where(m => m.BitsPerPixel == 32).ToList();
            var native = modes.OrderByDescending(m => m.Resolution.Width * m.Resolution.Height).ThenByDescending(m => m.RefreshHz).First();
            var wanted = modes.FirstOrDefault(m => m.Resolution == native.Resolution && m.RefreshHz == o.GlassesRefreshHz);
            if (wanted == default)
            {
                Info($"{o.GlassesRefreshHz} Hz not offered at {native.Resolution} (glasses UltraWide must be Off for 120 Hz); using {native}.");
                wanted = native;
            }

            if (!store.Exists)
            {
                await store.SaveAsync(topology.CaptureLayout(), stop).ConfigureAwait(false);
            }

            changedDesktop = true;

            // Virtual monitors.
            var specs = Enumerable.Range(1, Math.Clamp(o.ScreenCount, 1, WorkspaceLayout.MaxScreens)).Select(i => new ScreenSpec(i, o.Mode)).ToList();
            var placements = WorkspaceLayout.Compute(specs, new WorkspaceSettings { Preset = o.Preset, DistanceMeters = o.DistanceMeters });
            foreach (var spec in specs)
            {
                var vd = await provider.AddAsync(spec.Resolution, 60, stop).ConfigureAwait(false);
                virtuals.Add(vd);
                Info($"virtual monitor {spec.Id}: {vd.Resolution} → {vd.GdiDeviceName ?? "(not attached)"}");
            }

            await PrepareDesktopAsync(o, topology, virtuals, glasses, stop).ConfigureAwait(false);
            _screenNames = virtuals.Select(v => v.GdiDeviceName ?? "").ToArray();
            _screensMoveWithHead = true;

            // Other monitors to the glasses refresh (DWM clock, ADR-0009).
            if (o.SyncDesktopRefresh)
            {
                foreach (var m in topology.GetActiveMonitors())
                {
                    if (GlassesDisplayLocator.Identify(m) is not null || m.EdidManufacturer == "CHY" || Math.Abs(m.RefreshHz - wanted.RefreshHz) <= 1)
                    {
                        continue;
                    }

                    var match = topology.GetSupportedModes(m.GdiDeviceName).FirstOrDefault(x => x.Resolution == m.Resolution && x.RefreshHz == wanted.RefreshHz && x.BitsPerPixel == 32);
                    if (match == default)
                    {
                        Info($"{m.FriendlyName}: no {wanted.RefreshHz} Hz mode; left at {m.RefreshHz} Hz (may judder).");
                        continue;
                    }

                    desktopRestore.Add((m.GdiDeviceName, new DisplayMode(m.Resolution, (int)Math.Round(m.RefreshHz), 32)));
                    Info($"{m.FriendlyName} → {match.RefreshHz} Hz for the session: {(topology.TrySetMode(m.GdiDeviceName, match) ? "ok" : "rejected")}");
                }
            }

            // Glasses mode last (topology changes re-apply its saved mode).
            glasses = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors()) ?? glasses;
            if (glasses.Resolution != wanted.Resolution || Math.Abs(glasses.RefreshHz - wanted.RefreshHz) > 1)
            {
                Info($"glasses → {wanted}: {(topology.TrySetMode(glasses.GdiDeviceName, wanted) ? "ok" : "rejected")}");
                await Task.Delay(1500, stop).ConfigureAwait(false);
            }

            var monitors = topology.GetActiveMonitors();
            glasses = GlassesDisplayLocator.FindGlasses(monitors) ?? glasses;
            double? measuredHz = OutputTiming.MeasureVblankHz(glasses.GdiDeviceName, TimeSpan.FromSeconds(0.5));
            Info($"glasses: {glasses.Resolution} @ {glasses.RefreshHz} Hz (vblank {measuredHz:F1} Hz)");

            // GPU, scene, capture.
            using var gd = GraphicsDevice.CreateForMonitor(MonitorHandle(glasses));
            Info($"GPU: {gd.AdapterName}");
            using var scene = new WorkspaceScene(gd) { ClearColor = new Vortice.Mathematics.Color4(0.02f, 0.02f, 0.03f, 1f) };

            // declared after the device and scene, so disposed before them: a capture must not copy a frame into a
            // disposed scene (NullReferenceException in ScreenSurface.Update on stop, user 2026-11-28)
            using var stopCaptures = new CaptureStopper(captures);
            await MonitorCapture.RequestBorderlessAsync().ConfigureAwait(false);
            for (int i = 0; i < virtuals.Count; i++)
            {
                var m = monitors.FirstOrDefault(x => x.GdiDeviceName == virtuals[i].GdiDeviceName);
                if (m is null)
                {
                    Info($"virtual monitor {i + 1} not attached; skipped");
                    continue;
                }

                var surface = scene.AddScreen(placements[i], m.Resolution.Width, m.Resolution.Height);
                var capture = await OpenCaptureAsync(gd, m, stop).ConfigureAwait(false);
                capture.FrameArrived += f =>
                {
                    surface.Update(f.Texture, f.Width, f.Height);
                    Interlocked.Increment(ref capturedFrames);
                };
                capture.Start();
                captures.Add(capture);
            }

            // Tracking.
            lock (_poseLock)
            {
                _latest = new HeadPose(0, Quaternion.Identity, Quaternion.Identity, Vector3.Zero);
            }

            _tracker = new HeadTracker(new MadgwickFilter(o.FilterBeta) { AccelGate = o.AccelGate, RateGate = o.RateGate });
            _tracker.AutoCenter.Settings = o.AutoCenter;
            _stabilizer = new PoseStabilizer(StabilizerSettings.FromName(o.Stabilizer));
            if (o.Source != TrackingSource.Fixed)
            {
                IImuSource imu = o.Source == TrackingSource.Simulated
                    ? new SyntheticImuSource(new SyntheticImuOptions { Motion = SyntheticMotion.YawSweep, DurationSeconds = 24 * 3600, RealTime = true, AmplitudeDegrees = 50, PeriodSeconds = 8 })
                    : new XrealOneImuSource();
                var tracker = _tracker;
                trackingTask = Task.Run(async () =>
                {
                    // Reconnect until stopped: the glasses can drop or silence the IMU stream mid-session
                    // ([verified-hw] 2026-12-05); without this the screens froze until Stop.
                    string? outage = null;
                    while (true)
                    {
                        try
                        {
                            await foreach (var sample in imu.ReadAsync(stopTracking.Token).ConfigureAwait(false))
                            {
                                if (outage is not null)
                                {
                                    outage = null;
                                    Info("tracking: glasses connected again");
                                }

                                var pose = tracker.Update(sample);
                                lock (_poseLock)
                                {
                                    _latest = pose;
                                }
                            }

                            ReportOutage("the IMU stream ended");
                        }
                        catch (IOException ex)
                        {
                            ReportOutage(ex.Message);
                        }

                        await Task.Delay(TrackingRetryDelay, stopTracking.Token).ConfigureAwait(false);
                    }

                    void ReportOutage(string error)
                    {
                        if (outage != error)
                        {
                            outage = error;
                            Info($"tracking: {error} (retrying every {TrackingRetryDelay.TotalSeconds:0} s)");
                        }
                    }
                }, stopTracking.Token);
            }

            float predictSeconds = (float)(o.PredictMs / 1000.0);
            var stabilizer = _stabilizer;
            bool fixedPose = o.Source == TrackingSource.Fixed;
            long lastLatch = 0;
            Volatile.Write(ref _tiltDegrees, Math.Clamp(o.TiltDegrees, -WorkspaceOptions.MaxTiltDegrees, WorkspaceOptions.MaxTiltDegrees));
            var neckToEye = o.NeckModel ? ViewMath.DefaultNeckToEye : Vector3.Zero;
            HeadView Latch()
            {
                if (fixedPose)
                {
                    return new HeadView(Quaternion.Identity, Vector3.Zero);
                }

                Quaternion predicted;
                float speed;
                lock (_poseLock)
                {
                    predicted = _latest.PredictRelative(predictSeconds);
                    speed = _latest.AngularVelocity.Length() * 180f / MathF.PI;
                }

                long now = Stopwatch.GetTimestamp();
                float dt = lastLatch == 0 ? 0f : (float)Stopwatch.GetElapsedTime(lastLatch, now).TotalSeconds;
                lastLatch = now;
                var full = stabilizer.Filter(predicted, dt, speed);
                // View limited to the axes the user wants the screens to follow, plus the manual tilt.
                return ViewMath.ComposeView(full, o.Axes, Volatile.Read(ref _tiltDegrees), neckToEye);
            }

            // Present until stopped.
            using var presenter = new GlassesPresenter(gd, scene, GlassesOptics.Xreal1S, Latch, glasses.X, glasses.Y, glasses.Resolution.Width, glasses.Resolution.Height) { LatchLeadMs = o.LatchLeadMs };
            presenter.RecenterRequested += Recenter;
            DistanceMeters = o.DistanceMeters;
            var layoutSpecs = specs.Take(captures.Count).ToList();
            _setDistance = meters =>
            {
                DistanceMeters = Math.Clamp(meters, 0.5f, 4f);
                scene.SetPlacements(WorkspaceLayout.Compute(layoutSpecs, new WorkspaceSettings { Preset = o.Preset, DistanceMeters = DistanceMeters }));
                Info($"distance {DistanceMeters:F2} m");
                DistanceChanged?.Invoke(this, DistanceMeters);
            };
            presenter.DistanceStepRequested += step => _setDistance?.Invoke(DistanceMeters + step * 0.1f);
            presenter.TiltStepRequested += step => SetTilt(TiltDegrees + step);
            presenter.Start();
            if (presenter.UnavailableHotkeys.Count > 0)
            {
                Info($"hotkeys taken by another program: {string.Join(", ", presenter.UnavailableHotkeys)}");
            }

            Info($"running: {captures.Count} screen(s), stabilizer {o.Stabilizer}, axes {o.Axes}, tilt {TiltDegrees:+0.#;-0.#;0}°, neck model {(o.NeckModel ? "on" : "off")} — Ctrl+Alt+R recenter, Ctrl+Alt+Plus/Minus closer/farther, Ctrl+Alt+PageUp/PageDown screens up/down, Ctrl+Alt+Q stop");
            SetState(WorkspaceState.Running);
            _running?.TrySetResult();

            await WaitWhileRunningAsync(presenter, topology, glasses, stop).ConfigureAwait(false);

            SetState(WorkspaceState.Stopping);
            presenter.Stop();
            try
            {
                await presenter.Completion.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or System.Runtime.InteropServices.COMException)
            {
                Info($"render error: {ex.Message}");
            }

            LastSummary = new WorkspaceSummary(presenter.GetStats(), Interlocked.Read(ref capturedFrames), _tracker.SampleCount, _tracker.Current, _tracker.GyroBias);
            Info($"render: {presenter.GetStats()}");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Info("start cancelled");
        }
        catch (Exception ex)
        {
            // Never let a session failure escape to the caller (it crashed the app, [verified-hw]).
            LastError = ex;
            LastStopReason = WorkspaceStopReason.Error;
            Info($"error: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _screenNames = [];
            await stopTracking.CancelAsync().ConfigureAwait(false);
            try
            {
                await trackingTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // normal stop
            }
            catch (IOException ex)
            {
                Info($"tracking stopped: {ex.Message}");
            }

            foreach (var c in captures)
            {
                c.Dispose();
            }

            if (changedDesktop)
            {
                await RestoreDesktopAsync(provider, topology, store, virtuals, desktopRestore).ConfigureAwait(false);
            }

            _tracker = null;
            _stabilizer = null;
            _setDistance = null;
            SetState(LastError is null ? WorkspaceState.Stopped : WorkspaceState.Faulted);
            _running?.TrySetResult(); // unblock StartAsync if we failed before running
        }
    }

    /// <summary>
    /// Waits until the presenter ends, a stop is requested, or the glasses change resolution / disappear
    /// (switching the OSD UltraWide mode re-enumerates the glasses monitor).
    /// </summary>
    private async Task WaitWhileRunningAsync(GlassesPresenter presenter, CcdDisplayTopology topology, DisplayMonitor glasses, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && !presenter.Completion.IsCompleted)
        {
            await Task.WhenAny(presenter.Completion, Task.Delay(1000, CancellationToken.None)).ConfigureAwait(false);
            if (stop.IsCancellationRequested || presenter.Completion.IsCompleted)
            {
                break;
            }

            DisplayMonitor? now;
            try
            {
                now = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors());
            }
            catch (System.ComponentModel.Win32Exception)
            {
                continue; // topology changing right now; look again next second
            }

            if (now is null || now.Resolution != glasses.Resolution)
            {
                Info(now is null ? "glasses disconnected — stopping" : $"glasses changed to {now.Resolution} — stopping");
                LastStopReason = WorkspaceStopReason.GlassesDisplayChanged;
                return;
            }
        }

        if (LastStopReason == WorkspaceStopReason.None)
        {
            LastStopReason = WorkspaceStopReason.UserStopped;
        }
    }

    /// <summary>
    /// After creating virtual monitors: force their exact resolution, then order the desktop
    /// [desk][virtual 1..n][glasses]. Windows remembers a mode per monitor identity and our virtual
    /// monitors reuse ids, so a new 1280×1080 monitor came up at an old 1920×1080 mode and the
    /// reorder failed with ERROR_INVALID_PARAMETER (87) ([verified-hw] 2026-09-26). The order is a
    /// convenience (mouse path), so failing to apply it is logged, not fatal.
    /// Also makes the chosen virtual screen primary and moves app windows off the glasses monitor.
    /// </summary>
    private async Task PrepareDesktopAsync(WorkspaceOptions o, CcdDisplayTopology topology, List<VirtualDisplay> virtuals, DisplayMonitor glasses, CancellationToken stop)
    {
        await ArrangeDesktopAsync(o, topology, virtuals, glasses, stop).ConfigureAwait(false);
        if (o.MoveWindowsFromGlasses)
        {
            MoveWindowsFromGlasses(o, topology, virtuals);
        }
    }

    private void MoveWindowsFromGlasses(WorkspaceOptions o, CcdDisplayTopology topology, List<VirtualDisplay> virtuals)
    {
        try
        {
            var monitors = topology.GetActiveMonitors();
            var glasses = GlassesDisplayLocator.FindGlasses(monitors);
            string? targetName = virtuals.ElementAtOrDefault(Math.Max(0, o.PrimaryScreen - 1))?.GdiDeviceName ?? virtuals.FirstOrDefault()?.GdiDeviceName;
            var target = monitors.FirstOrDefault(m => m.GdiDeviceName == targetName);
            if (glasses is null || target is null)
            {
                return;
            }

            static System.Drawing.Rectangle Bounds(DisplayMonitor m) => new(m.X, m.Y, m.Resolution.Width, m.Resolution.Height);
            int moved = WindowMover.MoveWindows(Bounds(glasses), Bounds(target));
            if (moved > 0)
            {
                Info($"moved {moved} window(s) from the glasses display to virtual screen {virtuals.FindIndex(v => v.GdiDeviceName == targetName) + 1}");
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Info($"could not move windows off the glasses display: {ex.Message}");
        }
    }

    private async Task ArrangeDesktopAsync(WorkspaceOptions o, CcdDisplayTopology topology, List<VirtualDisplay> virtuals, DisplayMonitor glasses, CancellationToken stop)
    {
        await Task.Delay(1000, stop).ConfigureAwait(false);
        var forced = new List<VirtualDisplay>();
        foreach (var vd in virtuals.Where(v => v.GdiDeviceName is not null))
        {
            var current = topology.GetActiveMonitors().FirstOrDefault(m => m.GdiDeviceName == vd.GdiDeviceName);
            if (current is not null && current.Resolution != vd.Resolution)
            {
                bool ok = topology.TrySetMode(vd.GdiDeviceName!, new DisplayMode(vd.Resolution, vd.RefreshHz, 32));
                Info($"{vd.GdiDeviceName}: Windows restored {current.Resolution}; set {vd.Resolution}: {(ok ? "ok" : "rejected")}");
                forced.Add(vd);
            }
        }

        // Wait (up to 3 s) until every forced size is live: each mode change gives the monitor a new HMONITOR.
        for (int i = 0; i < 15 && forced.Count > 0; i++)
        {
            var live = topology.GetActiveMonitors();
            forced.RemoveAll(vd => live.Any(m => m.GdiDeviceName == vd.GdiDeviceName && m.Resolution == vd.Resolution));
            if (forced.Count > 0)
            {
                await Task.Delay(200, stop).ConfigureAwait(false);
            }
        }

        if (forced.Count > 0)
        {
            Info($"still not at the wanted size: {string.Join(", ", forced.Select(v => $"{v.GdiDeviceName} {v.Resolution}"))}");
        }

        await Task.Delay(800, stop).ConfigureAwait(false);
        var names = virtuals.Where(v => v.GdiDeviceName is not null).Select(v => v.GdiDeviceName!).ToList();
        int primaryIndex = o.PrimaryScreen > 0 && virtuals.ElementAtOrDefault(o.PrimaryScreen - 1)?.GdiDeviceName is { } primaryName
            ? names.IndexOf(primaryName)
            : -1;
        if (o.PrimaryScreen > 0)
        {
            Info(primaryIndex >= 0 ? $"primary monitor: virtual screen {o.PrimaryScreen}" : $"virtual screen {o.PrimaryScreen} does not exist; primary monitor kept");
        }

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                topology.ApplyLayout(WorkspaceArrangement.Arrange(topology.GetActiveMonitors(), names, glasses.GdiDeviceName, primaryIndex));
                await Task.Delay(1000, stop).ConfigureAwait(false);
                return;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Info($"desktop order attempt {attempt} failed: {ex.Message}");
                await Task.Delay(700, stop).ConfigureAwait(false);
            }
        }

        Info("could not reorder the desktop; the workspace runs anyway (the mouse may need to cross the glasses area)");
    }

    private async Task RestoreDesktopAsync(VirtualDisplayRsProvider provider, CcdDisplayTopology topology, LayoutSnapshotStore store, List<VirtualDisplay> virtuals, List<(string Gdi, DisplayMode Mode)> desktopRestore)
    {
        try
        {
            var virtualNames = virtuals.Where(v => v.GdiDeviceName is not null).Select(v => v.GdiDeviceName!).ToList();
            int returned = DeskWindows.ReturnFromVirtualScreens(topology.GetActiveMonitors(), virtualNames);
            if (returned > 0)
            {
                Info($"moved {returned} window(s) from the virtual screens to the desk monitor");
            }

            await provider.RemoveAllOwnedAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.Delay(1000, CancellationToken.None).ConfigureAwait(false);
            var saved = await store.LoadAsync(CancellationToken.None).ConfigureAwait(false);
            if (saved is not null)
            {
                topology.ApplyLayout(saved);
                store.Delete();
            }

            foreach (var (gdi, original) in desktopRestore)
            {
                topology.TrySetMode(gdi, original);
            }

            RescueStrays(topology);
            Info($"cleanup: virtual monitors removed, layout restored{(desktopRestore.Count > 0 ? ", desktop refresh restored" : "")}");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Info($"cleanup incomplete: {ex.Message} — run `xrs vdd clear` / `xrs display restore`.");
        }
    }
}

/// <summary>Disposes the captures when it goes out of scope (MonitorCapture.Dispose is idempotent).</summary>
internal sealed class CaptureStopper(List<MonitorCapture> captures) : IDisposable
{
    public void Dispose()
    {
        foreach (var capture in captures)
        {
            capture.Dispose();
        }
    }
}
