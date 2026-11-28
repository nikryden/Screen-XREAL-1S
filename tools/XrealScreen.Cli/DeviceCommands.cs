using System.CommandLine;
using System.Diagnostics;
using XrealScreen.Core.Devices;
using XrealScreen.Device.XrealOne;

namespace XrealScreen.Cli;

internal static class DeviceCommands
{
    public static Command CreateDevices()
    {
        var command = new Command("devices", "List known XREAL product IDs and their source.");
        command.SetAction(_ =>
        {
            Console.WriteLine($"Vendor ID 0x{GlassesCatalog.XrealVendorId:X4}");
            foreach (var p in GlassesCatalog.Products)
            {
                Console.WriteLine($"  PID 0x{p.ProductId:X4}  {p.Model,-10} {p.Transport,-8} {p.Source}");
            }

            return 0;
        });
        return command;
    }

    public static Command CreateProbe()
    {
        var host = new Option<string>("--host") { Description = "Glasses IP.", DefaultValueFactory = _ => OneEndpoints.Default.Host };
        var seconds = new Option<double>("--seconds") { Description = "How long to sample the IMU stream.", DefaultValueFactory = _ => 2.0 };
        var command = new Command("probe", "Check USB network adapter, TCP ports and IMU stream of connected One-series glasses.") { host, seconds };
        command.SetAction(async (parse, ct) =>
        {
            var endpoints = OneEndpoints.Default with { Host = parse.GetValue(host)! };
            return await ProbeAsync(endpoints, parse.GetValue(seconds), ct).ConfigureAwait(false);
        });
        return command;
    }

    public static Command CreateDevice()
    {
        var host = new Option<string>("--host") { Description = "Glasses IP.", DefaultValueFactory = _ => OneEndpoints.Default.Host };
        var info = new Command("info", "Show firmware, serial number and camera calibration read from the glasses (read-only; no update check).") { host };
        info.SetAction(async (parse, ct) =>
        {
            GlassesInfo glasses;
            try
            {
                glasses = await GlassesInfo.ReadAsync(OneEndpoints.Default with { Host = parse.GetValue(host)! }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                Console.WriteLine($"Could not read the glasses: {ex.Message}");
                return 2;
            }

            Console.WriteLine($"Software version : {glasses.SoftwareVersion}");
            Console.WriteLine($"DSP version      : {glasses.DspVersion}");
            Console.WriteLine($"Firmware         : {glasses.Firmware}  (XREAL's updater also shows a leading 15.x part not readable here)");
            Console.WriteLine($"Serial number    : {glasses.SerialNumber}");
            if (glasses.Calibration is { } c)
            {
                Console.WriteLine($"Calibration      : version {c.GlassesVersion}, {c.LastModified}");
                PrintCamera("Colour camera", c.RgbCamera);
                PrintCamera("Tracking camera", c.SlamCamera);
            }
            else
            {
                Console.WriteLine("Calibration      : not available");
            }

            return 0;
        });
        var settingName = new Argument<string>("setting") { Description = "brightness (0-9), dimmer (0 clear, 1 middle, 2 dark), display-input (0 = one picture), scene (0 = buttons enabled)." };
        settingName.AcceptOnlyFromAmong([.. ControlSetting.All.Select(s => s.Name)]);
        var value = new Argument<int>("value") { Description = "New value." };
        var set = new Command("set", "Change one glasses setting over the control port. Only the settings listed are allowed.") { settingName, value, host };
        set.SetAction(async (parse, ct) =>
        {
            var setting = ControlSetting.All.Single(s => s.Name == parse.GetValue(settingName));
            int level = parse.GetValue(value);
            if (level < setting.Min || level > setting.Max)
            {
                Console.WriteLine($"{setting.Name} must be {setting.Min}–{setting.Max}.");
                return 1;
            }

            try
            {
                var timeout = TimeSpan.FromSeconds(3);
                await using var control = await XrealControlClient.ConnectAsync(OneEndpoints.Default with { Host = parse.GetValue(host)! }, timeout, ct).ConfigureAwait(false);
                await control.SetAsync(setting, level, timeout, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                Console.WriteLine($"Could not set {setting.Name}: {ex.Message}");
                return 2;
            }

            Console.WriteLine($"Set {setting}: {level}. Check with `xrs device info` that the glasses still answer.");
            return 0;
        });
        var device = new Command("device", "Information read from, and a few settings sent to, the connected glasses.");
        device.Subcommands.Add(info);
        device.Subcommands.Add(set);
        device.Subcommands.Add(CreateLinkCommand("check", "Connect check: picture, USB network, ports, glasses identity, IMU rate.", sendSetup: false, host));
        device.Subcommands.Add(CreateLinkCommand("setup", "Send setup: the picture mode the workspace type wants, one picture and buttons enabled. Not while a workspace runs.", sendSetup: true, host));
        return device;
    }

    private static Command CreateLinkCommand(string name, string description, bool sendSetup, Option<string> host)
    {
        var workspace = new Option<string>("--workspace") { Description = "anchor (glasses anchor) or head (app head tracking). Default: the type saved in the app's settings." };
        workspace.AcceptOnlyFromAmong("anchor", "head");
        var command = new Command(name, description) { workspace, host };
        command.SetAction(async (parse, ct) =>
        {
            bool anchor = parse.GetValue(workspace) is { } w
                ? w == "anchor"
                : new XrealScreen.Host.WorkspaceSettingsStore().Load().Kind == XrealScreen.Host.WorkspaceKind.GlassesAnchor;
            var options = new XrealScreen.Host.GlassesLinkOptions { Endpoints = OneEndpoints.Default with { Host = parse.GetValue(host)! } };
            Console.WriteLine($"Workspace type: {(anchor ? "glasses anchor" : "app head tracking")}");
            var report = sendSetup
                ? await XrealScreen.Host.GlassesLink.SendSetupAsync(anchor, options, ct).ConfigureAwait(false)
                : await XrealScreen.Host.GlassesLink.CheckAsync(anchor, options, ct).ConfigureAwait(false);
            foreach (var item in report.Items)
            {
                string mark = item.State switch
                {
                    XrealScreen.Host.GlassesCheckState.Ok => "ok  ",
                    XrealScreen.Host.GlassesCheckState.Warning => "warn",
                    XrealScreen.Host.GlassesCheckState.Failed => "FAIL",
                    _ => "info",
                };
                Console.WriteLine($"  [{mark}] {item.Name,-20} {item.Detail}");
            }

            Console.WriteLine($"RESULT: {report.Title}");
            return report.Picture && report.DataLink ? 0 : 2;
        });
        return command;
    }

    private static void PrintCamera(string name, CameraCalibration? camera) =>
        Console.WriteLine(camera is null
            ? $"{name,-17}: none"
            : $"{name,-17}: {camera.Width}x{camera.Height}, field of view {camera.HorizontalFovDegrees:F0}° x {camera.VerticalFovDegrees:F0}°");

    private static async Task<int> ProbeAsync(OneEndpoints endpoints, double seconds, CancellationToken ct)
    {
        Console.WriteLine("1) USB network adapter (expect PC address 169.254.2.x)");
        var adapters = NcmAdapterLocator.FindCandidates(endpoints.Host);
        if (adapters.Count == 0)
        {
            Console.WriteLine("   none found — are the glasses plugged in and is the adapter enabled? (Get-NetAdapter)");
        }

        foreach (var a in adapters)
        {
            Console.WriteLine($"   {a.Name} | {a.Description} | {a.LocalAddress} | {a.Status}");
        }

        Console.WriteLine($"2) TCP ports on {endpoints.Host}");
        var open = new List<string>();
        foreach (var (name, port) in endpoints.AllPorts())
        {
            var elapsed = await NcmAdapterLocator.TryConnectAsync(endpoints.Host, port, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            Console.WriteLine($"   {port} {name,-9} {(elapsed is null ? "closed/unreachable" : $"open ({elapsed.Value.TotalMilliseconds:F0} ms)")}");
            if (elapsed is not null)
            {
                open.Add(name);
            }
        }

        if (!open.Contains("stream"))
        {
            Console.WriteLine("RESULT: IMU stream port not reachable. Record this in docs/findings/xreal-one-protocol.md.");
            return 2;
        }

        Console.WriteLine($"3) IMU stream for {seconds:F1} s");
        var source = new XrealOneImuSource(new XrealOneImuOptions { Endpoints = endpoints });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        long samples = 0;
        long firstNs = 0, lastNs = 0;
        var sw = Stopwatch.StartNew();
        try
        {
            await foreach (var s in source.ReadAsync(cts.Token).ConfigureAwait(false))
            {
                if (samples++ == 0)
                {
                    firstNs = s.TimestampNs;
                    Console.WriteLine($"   first sample: gyro={s.Gyro} accel={s.Accel} |a|={s.Accel.Length():F3} temp={s.TemperatureC:F1}");
                }

                lastNs = s.TimestampNs;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
        }
        catch (IOException ex)
        {
            Console.WriteLine($"   stream error: {ex.Message}");
        }

        double hostRate = samples / sw.Elapsed.TotalSeconds;
        double deviceSpan = (lastNs - firstNs) / 1e9;
        Console.WriteLine($"   framer: {source.Framer.Stats}");
        Console.WriteLine($"   samples={samples} hostRate={hostRate:F0}/s deviceClockSpan={deviceSpan:F3}s (compare with {sw.Elapsed.TotalSeconds:F3}s wall)");
        Console.WriteLine(samples > 0
            ? "RESULT: IMU stream decoded. Next: `xrs imu record`."
            : "RESULT: connected but no IMU reports decoded. Capture raw bytes with `xrs imu record` and analyse.");
        return samples > 0 ? 0 : 3;
    }

}
