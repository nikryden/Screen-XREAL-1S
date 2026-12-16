using System.Diagnostics;
using System.Net.Sockets;
using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Workspace;
using XrealScreen.Device.XrealOne;
using XrealScreen.Display;

namespace XrealScreen.Host;

public enum GlassesCheckState
{
    Ok,
    Warning,
    Failed,
    Info,
}

/// <summary>One line of the connect checklist.</summary>
public sealed record GlassesCheckItem(string Name, GlassesCheckState State, string Detail);

/// <summary>What <see cref="GlassesLink"/> found (and sent). <see cref="Items"/> is the checklist.</summary>
public sealed record GlassesLinkReport(string Title, bool Picture, bool DataLink, IReadOnlyList<GlassesCheckItem> Items);

public sealed record GlassesLinkOptions
{
    public OneEndpoints Endpoints { get; init; } = OneEndpoints.Default;

    /// <summary>
    /// Opens the IMU stream for <see cref="ImuSampleTime"/>. Leave off while a workspace or head look reads the stream:
    /// a second stream client next to the running one is untested.
    /// </summary>
    public bool SampleImu { get; init; } = true;

    public TimeSpan ImuSampleTime { get; init; } = TimeSpan.FromSeconds(0.5);

    public TimeSpan PortTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
}

/// <summary>
/// Connect check (picture, USB network, ports, glasses identity, IMU rate) and Send setup (the picture mode the
/// workspace type wants + one picture and buttons enabled over the control port). The OSD settings Anchor/Follow,
/// UltraWide and Stabilizer are not on the USB link; the checklist tells the user what to set (ADR-0010).
/// Send setup changes the glasses mode, so do not call it while a workspace runs (the engine owns the modes then).
/// Idea from the fork nielsver/XrealScreen (<c>Host/GlassesLink.cs</c>), written on our own clients.
/// </summary>
public static class GlassesLink
{
    private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(3);

    public static Task<GlassesLinkReport> CheckAsync(bool glassesAnchor, GlassesLinkOptions? options, CancellationToken cancellationToken) =>
        InspectAsync(glassesAnchor, sendSetup: false, options ?? new GlassesLinkOptions(), new CcdDisplayTopology(), cancellationToken);

    public static Task<GlassesLinkReport> SendSetupAsync(bool glassesAnchor, GlassesLinkOptions? options, CancellationToken cancellationToken) =>
        InspectAsync(glassesAnchor, sendSetup: true, options ?? new GlassesLinkOptions(), new CcdDisplayTopology(), cancellationToken);

    /// <summary>Title of the report from the two halves of the link.</summary>
    public static string Summarize(bool picture, bool dataLink) => (picture, dataLink) switch
    {
        (true, true) => "Glasses connected",
        (true, false) => "Picture connected, data link not reachable",
        (false, true) => "Data link connected, no picture",
        _ => "Glasses not connected",
    };

    /// <summary>The glasses menu settings for the workspace type (not sent over USB).</summary>
    public static string OsdHint(bool glassesAnchor) => glassesAnchor
        ? "Set in the glasses menu: Anchor, and UltraWide 32:9, 21:9 or 16:18."
        : "Set in the glasses menu: UltraWide Off, Follow, Stabilizer off.";

    /// <summary>Checklist line for a mode choice (nothing sent).</summary>
    public static GlassesCheckItem DescribeChoice(PictureSetupChoice choice, DisplayMonitor glasses, bool glassesAnchor)
    {
        ArgumentNullException.ThrowIfNull(glasses);
        return choice switch
        {
            { Problem: PictureSetupProblem.UltraWideOffInGlasses } => new("Picture mode", GlassesCheckState.Warning,
                "UltraWide is Off in the glasses. Glasses anchor needs UltraWide 32:9, 21:9 or 16:18 (glasses menu → Spatial Screen → UltraWide Mode)."),
            { Problem: PictureSetupProblem.UltraWideOnInGlasses } => new("Picture mode", GlassesCheckState.Warning,
                "UltraWide is on in the glasses. App head tracking needs UltraWide Off (only then 120 Hz is offered)."),
            { Mode: { } m } when GlassesPictureSetup.IsCurrent(glasses, m) => new("Picture mode", GlassesCheckState.Ok,
                $"{m.Resolution} @ {m.RefreshHz} Hz, right for {(glassesAnchor ? "glasses anchor" : "app head tracking")}."),
            { Mode: { } m } => new("Picture mode", GlassesCheckState.Warning,
                $"{glasses.Resolution} @ {Hz(glasses)} Hz; Send setup asks for {m.Resolution} @ {m.RefreshHz} Hz."),
            _ => new("Picture mode", GlassesCheckState.Failed, "Windows reports no modes for the glasses."),
        };
    }

    internal static async Task<GlassesLinkReport> InspectAsync(bool glassesAnchor, bool sendSetup, GlassesLinkOptions options, IDisplayTopology topology, CancellationToken cancellationToken)
    {
        var items = new List<GlassesCheckItem>();

        // Picture (Windows monitor).
        var glasses = FindGlasses(topology);
        if (glasses is null)
        {
            items.Add(new("Picture", GlassesCheckState.Failed, "No glasses monitor. Plug them into USB-C; Windows must extend the desktop onto them."));
        }
        else
        {
            items.Add(new("Picture", GlassesCheckState.Ok, Describe(glasses, GlassesSignal.NativeResolution(topology, glasses))));
            items.Add(await PictureModeAsync(topology, glasses, glassesAnchor, sendSetup, cancellationToken).ConfigureAwait(false));
        }

        // USB network adapter.
        var endpoints = options.Endpoints;
        var adapters = NcmAdapterLocator.FindCandidates(endpoints.Host);
        items.Add(adapters.Count == 0
            ? new("USB network", GlassesCheckState.Failed, "No adapter on 169.254.2.x. The picture can work while this link is down: unplug the glasses, wait a few seconds, plug them in again.")
            : new("USB network", GlassesCheckState.Ok, string.Join("; ", adapters.Select(a => $"{a.Description}, {a.LocalAddress}, {a.Status}"))));

        // Ports, in parallel (each waits up to PortTimeout).
        var ports = endpoints.AllPorts().ToList();
        var times = await Task.WhenAll(ports.Select(p => NcmAdapterLocator.TryConnectAsync(endpoints.Host, p.Port, options.PortTimeout, cancellationToken))).ConfigureAwait(false);
        bool streamOpen = false, controlOpen = false;
        for (int i = 0; i < ports.Count; i++)
        {
            bool open = times[i] is not null;
            items.Add(new($"Port {ports[i].Port} ({ports[i].Name})", open ? GlassesCheckState.Ok : GlassesCheckState.Failed,
                open ? $"open, {times[i]!.Value.TotalMilliseconds:0} ms" : "not reachable"));
            streamOpen |= open && ports[i].Port == endpoints.StreamPort;
            controlOpen |= open && ports[i].Port == endpoints.ControlPort;
        }

        // Identity + control setup.
        bool identity = false;
        if (controlOpen)
        {
            identity = await ControlAsync(endpoints, sendSetup, items, cancellationToken).ConfigureAwait(false);
        }
        else if (sendSetup)
        {
            items.Add(new("Control setup", GlassesCheckState.Failed, "Not sent: the control port is not reachable."));
        }

        // IMU rate.
        bool imu = false;
        if (streamOpen && options.SampleImu)
        {
            (imu, var item) = await SampleImuAsync(endpoints, options.ImuSampleTime, cancellationToken).ConfigureAwait(false);
            items.Add(item);
        }
        else if (streamOpen)
        {
            items.Add(new("IMU stream", GlassesCheckState.Info, "Not sampled: the stream is in use by the running workspace or head look."));
            imu = true;
        }

        items.Add(new("Glasses menu", GlassesCheckState.Info, OsdHint(glassesAnchor)));
        bool picture = glasses is not null;
        bool data = imu || identity;
        return new GlassesLinkReport(Summarize(picture, data), picture, data, items);
    }

    private static async Task<GlassesCheckItem> PictureModeAsync(IDisplayTopology topology, DisplayMonitor glasses, bool glassesAnchor, bool sendSetup, CancellationToken cancellationToken)
    {
        IReadOnlyList<DisplayMode> modes;
        try
        {
            modes = topology.GetSupportedModes(glasses.GdiDeviceName);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new("Picture mode", GlassesCheckState.Failed, $"Could not read the modes Windows offers: {ex.Message}");
        }

        var choice = GlassesPictureSetup.Choose(glassesAnchor, modes);
        if (!sendSetup || choice.Mode is not { } wanted || GlassesPictureSetup.IsCurrent(glasses, wanted))
        {
            return DescribeChoice(choice, glasses, glassesAnchor);
        }

        string target = $"{wanted.Resolution} @ {wanted.RefreshHz} Hz";
        if (!topology.TrySetMode(glasses.GdiDeviceName, wanted))
        {
            return new("Picture mode", GlassesCheckState.Failed, $"Windows rejected {target}.");
        }

        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
        var now = FindGlasses(topology);
        return now is not null && GlassesPictureSetup.IsCurrent(now, wanted)
            ? new("Picture mode", GlassesCheckState.Ok, $"Sent {target}.")
            : new("Picture mode", GlassesCheckState.Warning, $"Windows accepted {target}, but the glasses now show {(now is null ? "no picture" : $"{now.Resolution} @ {Hz(now)} Hz")}.");
    }

    private static async Task<bool> ControlAsync(OneEndpoints endpoints, bool sendSetup, List<GlassesCheckItem> items, CancellationToken cancellationToken)
    {
        bool identity = false;
        try
        {
            await using var control = await XrealControlClient.ConnectAsync(endpoints, ControlTimeout, cancellationToken).ConfigureAwait(false);
            string version = await control.GetSoftwareVersionAsync(ControlTimeout, cancellationToken).ConfigureAwait(false);
            string serial = await control.GetSerialNumberAsync(ControlTimeout, cancellationToken).ConfigureAwait(false);
            items.Add(new("Glasses", GlassesCheckState.Ok, $"serial {serial}, software {version}"));
            identity = true;
            if (sendSetup)
            {
                await control.SetSingleImageAsync(ControlTimeout, cancellationToken).ConfigureAwait(false);
                await control.SetButtonsEnabledAsync(ControlTimeout, cancellationToken).ConfigureAwait(false);
                items.Add(new("Control setup", GlassesCheckState.Ok, "Sent: one picture (not side-by-side), glasses buttons enabled."));
            }
        }
        catch (Exception ex) when (IsLinkError(ex, cancellationToken))
        {
            items.Add(new(identity ? "Control setup" : "Glasses", GlassesCheckState.Failed, $"The control port opened but the glasses did not answer: {ex.Message}"));
        }

        return identity;
    }

    private static async Task<(bool Ok, GlassesCheckItem Item)> SampleImuAsync(OneEndpoints endpoints, TimeSpan time, CancellationToken cancellationToken)
    {
        var source = new XrealOneImuSource(new XrealOneImuOptions { Endpoints = endpoints, ConnectTimeout = TimeSpan.FromSeconds(1.5) });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(time);
        long samples = 0;
        var clock = Stopwatch.StartNew();
        string? error = null;
        try
        {
            await foreach (var _ in source.ReadAsync(cts.Token).ConfigureAwait(false))
            {
                samples++;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (IsLinkError(ex, cancellationToken))
        {
            error = ex.Message;
        }

        if (samples > 0)
        {
            return (true, new("IMU stream", GlassesCheckState.Ok, $"{samples} samples in {clock.Elapsed.TotalSeconds:0.0} s (about {samples / clock.Elapsed.TotalSeconds:0} Hz)."));
        }

        return (false, new("IMU stream", GlassesCheckState.Failed, error is null ? "The port opened but sent no samples." : $"Error: {error}"));
    }

    private static bool IsLinkError(Exception ex, CancellationToken cancellationToken) =>
        ex is IOException or SocketException or TimeoutException or InvalidDataException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static DisplayMonitor? FindGlasses(IDisplayTopology topology)
    {
        try
        {
            return GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors());
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string Describe(DisplayMonitor glasses, Resolution native)
    {
        string name = string.IsNullOrWhiteSpace(glasses.FriendlyName) ? GlassesDisplayLocator.Identify(glasses)?.ToString() ?? "Glasses" : glasses.FriendlyName;
        string ultra = AnchorSplit.IsUltrawideSignal(native) ? glasses.Resolution == native ? "UltraWide" : $"UltraWide ({native} native)" : "UltraWide Off";
        return $"{name} ({glasses.EdidId}) on {glasses.GdiDeviceName}, {glasses.Resolution} @ {Hz(glasses)} Hz, {ultra}";
    }

    private static int Hz(DisplayMonitor m) => (int)Math.Round(m.RefreshHz);
}
