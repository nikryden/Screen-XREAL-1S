using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using XrealScreen.Host.Hands;
using XrealScreen.Vision.Hands;

namespace XrealScreen.App.ViewModels;

/// <summary>
/// Hands page (M9 E3, ADR-0016): hand control with the XREAL Eye. The camera is on only while hand control runs
/// (Start / Stop, Ctrl+Alt+J, tray). Points into the glasses monitor, or into the virtual screens of a Glasses anchor
/// workspace; restarts on its own when a workspace starts or stops, because the target area changes.
/// "Show my hands" draws both hands as outlines in the glasses; "Show hands only" runs the camera for the outlines
/// without moving the pointer.
/// </summary>
public sealed partial class HandsViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly SessionViewModel _session;
    private readonly HandControlService _service = new();
    private readonly DispatcherQueueTimer _statusTimer;
    private bool _restarting;
    private bool _movePointer = true;

    public HandsViewModel(DispatcherQueue dispatcher, SessionViewModel session)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ClickModeIndex = Math.Clamp(App.Preferences.HandClickMode, 0, 2);
        _service.Click = ClickModeFromIndex(ClickModeIndex);
        ShowHands = App.Preferences.HandShowOutlines;
        _service.ShowHands = ShowHands;
        _service.Message += message => _dispatcher.TryEnqueue(() => LastMessage = message);
        _service.Stopped += () => _dispatcher.TryEnqueue(OnServiceStopped);
        _statusTimer = dispatcher.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromMilliseconds(500);
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionViewModel.IsRunning))
            {
                _ = RestartForNewAreaAsync();
            }
        };
        ModelsFound = HandModels.Find() is { } models && HandTracker.ModelsExist(models);
        RefreshCalibration();
    }

    /// <summary>Raised when hand control starts or stops (tray check mark).</summary>
    public event Action<bool>? RunningChanged;

    public IReadOnlyList<string> ClickModeNames { get; } =
    [
        "Pinch or hold still (dwell 1.2 s)",
        "Pinch only (thumb to index finger)",
        "Hold still only (dwell 1.2 s)",
    ];

    [ObservableProperty]
    public partial int ClickModeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(CalibrateCommand), nameof(ShowHandsOnlyCommand))]
    public partial bool IsRunning { get; set; }

    public bool IsStopped => !IsRunning;

    /// <summary>False when the hand models are missing (dev: tools\Convert-HandModels.ps1).</summary>
    public bool ModelsFound { get; }

    public bool ModelsMissing => !ModelsFound;

    [ObservableProperty]
    public partial string Status { get; set; } = "Off - the camera is not in use.";

    [ObservableProperty]
    public partial string Stats { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CalibrationText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>Draw both hands as outlines in the glasses while hand control runs (saved).</summary>
    [ObservableProperty]
    public partial bool ShowHands { get; set; }

    partial void OnShowHandsChanged(bool value)
    {
        _service.ShowHands = value;
        if (App.Preferences.HandShowOutlines != value)
        {
            App.Preferences.HandShowOutlines = value;
            App.Preferences.Save();
        }
    }

    partial void OnClickModeIndexChanged(int value)
    {
        _service.Click = ClickModeFromIndex(value);
        App.Preferences.HandClickMode = value;
        App.Preferences.Save();
    }

    [RelayCommand(CanExecute = nameof(IsStopped))]
    private void Start() => StartCore(calibrate: false);

    /// <summary>Camera on for the hand outlines only: the pointer is not moved and nothing is clicked.</summary>
    [RelayCommand(CanExecute = nameof(IsStopped))]
    private void ShowHandsOnly() => StartCore(calibrate: false, movePointer: false);

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task StopAsync() => await _service.StopAsync().ConfigureAwait(true);

    /// <summary>Calibrate: starts hand control first when it is off.</summary>
    [RelayCommand]
    private void Calibrate()
    {
        if (_service.IsRunning)
        {
            _service.Calibrate();
        }
        else
        {
            StartCore(calibrate: true);
        }
    }

    /// <summary>Ctrl+Alt+J and the tray item: on when off, off when on.</summary>
    public void Toggle()
    {
        if (_service.IsRunning)
        {
            _ = _service.StopAsync();
        }
        else
        {
            StartCore(calibrate: false);
        }
    }

    private void StartCore(bool calibrate, bool movePointer = true)
    {
        if (!ModelsFound)
        {
            LastMessage = "Hand models not found: run tools\\Convert-HandModels.ps1 (needs Python), then restart XrealScreen.";
            return;
        }

        if (_session.HandTargetArea(out string reason) is not { } area)
        {
            LastMessage = reason;
            return;
        }

        try
        {
            _service.Start(area, calibrate, movePointer: movePointer);
        }
        catch (InvalidOperationException ex)
        {
            LastMessage = ex.Message;
            return;
        }

        _movePointer = movePointer;
        IsRunning = true;
        RunningChanged?.Invoke(true);
        if (!movePointer)
        {
            LastMessage = _service.SavedCalibration is null
                ? "Showing your hands in the glasses (the pointer does not move). Not calibrated: Calibrate places the outlines where you point."
                : "Showing your hands in the glasses (the pointer does not move). Stop or Ctrl+Alt+J turns the camera off.";
        }
        else if (!calibrate && _service.SavedCalibration is not null)
        {
            LastMessage = $"Hand control on ({area.Width}×{area.Height} at {area.X},{area.Y}). Ctrl+Alt+J turns it off.";
        }

        _statusTimer.Start();
        RefreshStatus();
    }

    private async Task RestartForNewAreaAsync()
    {
        if (!_service.IsRunning || _restarting)
        {
            return;
        }

        _restarting = true;
        try
        {
            await _service.StopAsync().ConfigureAwait(true);
            await Task.Delay(1500).ConfigureAwait(true); // the virtual screens settle
            StartCore(calibrate: false, movePointer: _movePointer);
            if (IsRunning)
            {
                LastMessage = "The workspace changed, so hand control restarted on the new screens. Calibrate again if the pointer is off.";
            }
        }
        finally
        {
            _restarting = false;
        }
    }

    private void OnServiceStopped()
    {
        if (_service.IsRunning)
        {
            return;
        }

        _statusTimer.Stop();
        IsRunning = false;
        if (!_restarting)
        {
            RunningChanged?.Invoke(false);
        }

        Status = "Off - the camera is not in use.";
        Stats = string.Empty;
        RefreshCalibration();
    }

    private void RefreshStatus()
    {
        var s = _service.Status;
        if (!s.Running)
        {
            return;
        }

        Status = s.Calibrating ? "Calibrating - follow the dots in the glasses (Esc cancels). Camera on." : s.State switch
        {
            HandControlState.Starting => "Connecting to the XREAL Eye… Camera on.",
            HandControlState.NoHand => "No hand in view. Camera on.",
            HandControlState.Active => "Your hand moves the pointer. Camera on.",
            HandControlState.PausedByRealInput => "Paused: you used the mouse or keyboard. Camera on.",
            HandControlState.OutputOff when !_service.MovesPointer => "Showing your hands; the pointer does not move. Camera on.",
            HandControlState.OutputOff => "Tracking only. Camera on.",
            HandControlState.Reconnecting => "Camera stream lost; reconnecting…",
            _ => "Camera on.",
        };
        Stats = string.Create(CultureInfo.CurrentCulture,
                $"{s.FramesPerSecond:F0} frames/s · hand found {s.FoundPercent:F0} % · {s.ProcessMs:F1} ms per frame on the {(s.OnGpu ? "graphics card" : "CPU")} (picture {s.Split.BlurMs:F1} · find {s.Split.PalmMs:F1} · follow {s.Split.LandmarksMs:F1} · slowest {s.SlowestMs:F0})")
            + (ShowHands || !_service.MovesPointer ? string.Create(CultureInfo.CurrentCulture, $" · hands in view: {s.HandsInView}{(s.WeakHands > 0 ? $" ({s.WeakHands} unsure)" : "")}") : string.Empty)
            + (s.SkippedPerSecond >= 0.5 ? string.Create(CultureInfo.CurrentCulture, $" · skipped {s.SkippedPerSecond:F0} frames/s (tracking was busy)") : string.Empty);
        RefreshCalibration();
        if (s.Calibrating)
        {
            CalibrationText = "Calibrating now - the result shows here when all 5 dots are done. " + CalibrationText;
        }
    }

    private void RefreshCalibration() =>
        CalibrationText = _service.SavedCalibration is { } c
            ? string.Create(CultureInfo.CurrentCulture, $"Saved calibration from {c.Created.LocalDateTime:g} (error {c.RmsError:F3}{(c.RmsError > 0.05 ? ", high: calibrate again" : "")}).")
            : "Not calibrated yet: Start calibrates first.";

    private static ClickMode ClickModeFromIndex(int index) => index switch
    {
        1 => ClickMode.Pinch,
        2 => ClickMode.Dwell,
        _ => ClickMode.Both,
    };

    public void Dispose()
    {
        _statusTimer.Stop();
        _service.StopAsync().GetAwaiter().GetResult();
    }
}
