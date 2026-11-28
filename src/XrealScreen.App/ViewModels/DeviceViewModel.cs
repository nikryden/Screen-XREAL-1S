using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using XrealScreen.Device.XrealOne;
using XrealScreen.Host;

namespace XrealScreen.App.ViewModels;

/// <summary>One label/value row in the Glasses panel.</summary>
public sealed record GlassesDetail(string Label, string Value);

/// <summary>Device page: connect check and Send setup (`GlassesLink`, same as `xrs device check|setup`) and what the glasses report (`xrs device info`).</summary>
public sealed partial class DeviceViewModel : ObservableObject
{
    /// <summary>Firmware, serial number and cameras read over the control port (read-only, no update check).</summary>
    public ObservableCollection<GlassesDetail> GlassesDetails { get; } = [];

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = "Not checked";

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Plug in the glasses and select Check connection.";

    [ObservableProperty]
    public partial InfoBarSeverity Severity { get; set; } = InfoBarSeverity.Informational;

    [ObservableProperty]
    public partial string GlassesHint { get; set; } = "Read after Check connection, or select Read glasses info.";

    /// <summary>The connect checklist (picture, USB network, ports, identity, IMU rate, glasses menu hint).</summary>
    public ObservableCollection<GlassesCheckItem> CheckItems { get; } = [];

    /// <summary>True while a workspace or head look runs: the IMU stream is in use and the engine owns the glasses mode.</summary>
    private static bool GlassesInUse => !App.Session.IsIdle || App.HeadLook.IsRunning;

    /// <summary>Checklist mark for x:Bind.</summary>
    public static string Mark(GlassesCheckState state) => state switch
    {
        GlassesCheckState.Ok => "✓",
        GlassesCheckState.Warning => "!",
        GlassesCheckState.Failed => "✗",
        _ => "i",
    };

    [RelayCommand]
    private Task CheckAsync(CancellationToken cancellationToken) => RunLinkAsync(sendSetup: false, cancellationToken);

    /// <summary>Sends the picture mode the selected workspace type wants, plus one picture and buttons enabled.</summary>
    [RelayCommand]
    private Task SendSetupAsync(CancellationToken cancellationToken) => RunLinkAsync(sendSetup: true, cancellationToken);

    private async Task RunLinkAsync(bool sendSetup, CancellationToken cancellationToken)
    {
        bool anchor = App.Workspace.IsGlassesAnchor;
        if (sendSetup && GlassesInUse)
        {
            StatusTitle = "Stop the workspace first";
            StatusMessage = "Send setup changes the glasses picture mode, which the running workspace or head look owns.";
            Severity = InfoBarSeverity.Warning;
            return;
        }

        CheckItems.Clear();
        StatusTitle = sendSetup ? "Sending setup…" : "Checking…";
        StatusMessage = string.Empty;
        Severity = InfoBarSeverity.Informational;

        var options = new GlassesLinkOptions { SampleImu = !GlassesInUse };
        var report = await Task.Run(
            () => sendSetup ? GlassesLink.SendSetupAsync(anchor, options, cancellationToken) : GlassesLink.CheckAsync(anchor, options, cancellationToken),
            cancellationToken).ConfigureAwait(true);
        foreach (var item in report.Items)
        {
            CheckItems.Add(item);
        }

        StatusTitle = report.Title;
        bool warnings = report.Items.Any(i => i.State is GlassesCheckState.Warning or GlassesCheckState.Failed);
        StatusMessage = $"For {(anchor ? "glasses anchor" : "app head tracking")} (Screens page). "
            + (warnings ? "See the checklist below." : "Everything this app can check is ready.");
        Severity = report.Picture && report.DataLink
            ? warnings ? InfoBarSeverity.Warning : InfoBarSeverity.Success
            : InfoBarSeverity.Error;

        if (report.DataLink && report.Items.Any(i => i.Name == "Glasses" && i.State == GlassesCheckState.Ok))
        {
            await ReadGlassesInfoAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ReadGlassesInfoAsync(CancellationToken cancellationToken)
    {
        GlassesDetails.Clear();
        GlassesHint = "Reading…";
        GlassesInfo info;
        try
        {
            info = await Task.Run(() => GlassesInfo.ReadAsync(OneEndpoints.Default, cancellationToken), cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException)
        {
            GlassesHint = $"Could not read the glasses: {ex.Message}";
            return;
        }

        GlassesDetails.Add(new("Software version", info.SoftwareVersion));
        GlassesDetails.Add(new("DSP version", info.DspVersion));
        GlassesDetails.Add(new("Serial number", info.SerialNumber));
        if (info.Calibration is { } c)
        {
            GlassesDetails.Add(new("Colour camera", Describe(c.RgbCamera)));
            GlassesDetails.Add(new("Tracking camera", Describe(c.SlamCamera)));
            GlassesDetails.Add(new("Factory calibration", $"version {c.GlassesVersion}, {c.LastModified}"));
        }

        GlassesHint = "XREAL's updater (xreal.com/ota) shows the full firmware, including a leading 15.x part the glasses do not report here.";
    }

    /// <summary>Brightness 0–9 last set from this page. The glasses do not report their level, so this starts in the middle.</summary>
    [ObservableProperty]
    public partial double Brightness { get; set; } = 5;

    [ObservableProperty]
    public partial string ControlHint { get; set; } = "The glasses do not report their current brightness or dimmer. Moving the slider or choosing a dimmer level sets it.";

    private int? _pendingBrightness;
    private bool _sendingBrightness;

    partial void OnBrightnessChanged(double value)
    {
        _pendingBrightness = (int)Math.Round(value);
        if (!_sendingBrightness)
        {
            _ = SendBrightnessAsync(CancellationToken.None);
        }
    }

    /// <summary>A slider drag produces many values: only the latest is sent, one request at a time.</summary>
    private async Task SendBrightnessAsync(CancellationToken cancellationToken)
    {
        _sendingBrightness = true;
        try
        {
            while (_pendingBrightness is int level)
            {
                _pendingBrightness = null;
                await SendSettingAsync(ControlSetting.Brightness, level, cancellationToken).ConfigureAwait(true);
            }
        }
        finally
        {
            _sendingBrightness = false;
        }
    }

    /// <summary>Dimmer level from the button: "0" clear, "1" middle, "2" dark.</summary>
    [RelayCommand]
    private Task SetDimmerAsync(string level, CancellationToken cancellationToken) =>
        SendSettingAsync(ControlSetting.Dimmer, int.Parse(level, System.Globalization.CultureInfo.InvariantCulture), cancellationToken);

    private async Task SendSettingAsync(ControlSetting setting, int value, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(async () =>
            {
                var timeout = TimeSpan.FromSeconds(3);
                await using var control = await XrealControlClient.ConnectAsync(OneEndpoints.Default, timeout, cancellationToken).ConfigureAwait(false);
                await control.SetAsync(setting, value, timeout, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(true);
            ControlHint = $"Set {setting.Name} to {value}.";
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException)
        {
            ControlHint = $"Could not set {setting.Name}: {ex.Message}";
        }
    }

    private static string Describe(CameraCalibration? camera) =>
        camera is null ? "none" : $"{camera.Width} × {camera.Height}, field of view {camera.HorizontalFovDegrees:F0}° × {camera.VerticalFovDegrees:F0}°";
}
