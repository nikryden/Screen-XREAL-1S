using XrealScreen.Core.Workspace;
using XrealScreen.Display;

namespace XrealScreen.Host;

/// <summary>What the glasses currently send to Windows, described for the UI.</summary>
public static class GlassesSignal
{
    /// <summary>Current glasses resolution, or null when the glasses are not an active monitor.</summary>
    public static Resolution? CurrentResolution()
    {
        try
        {
            return GlassesDisplayLocator.FindGlasses(new CcdDisplayTopology().GetActiveMonitors())?.Resolution;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The glasses' native (largest) resolution — it shows the OSD UltraWide setting even when Windows runs them
    /// at a smaller mode. Null when the glasses are not an active monitor.
    /// </summary>
    public static Resolution? NativeResolution()
    {
        try
        {
            var topology = new CcdDisplayTopology();
            return GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors()) is { } glasses ? NativeResolution(topology, glasses) : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Native resolution of <paramref name="glasses"/>; its current one when Windows lists no modes.</summary>
    public static Resolution NativeResolution(XrealScreen.Core.Abstractions.IDisplayTopology topology, XrealScreen.Core.Abstractions.DisplayMonitor glasses)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(glasses);
        return GlassesPictureSetup.NativeResolution(topology.GetSupportedModes(glasses.GdiDeviceName)) ?? glasses.Resolution;
    }

    public static string Describe(int screenCount, int gapPixels = 0, AnchorAspect aspect = AnchorAspect.Fill)
    {
        try
        {
            var topology = new CcdDisplayTopology();
            var glasses = GlassesDisplayLocator.FindGlasses(topology.GetActiveMonitors());
            if (glasses is null)
            {
                return "Glasses not detected as a monitor (connect them; Windows must extend the desktop).";
            }

            var r = NativeResolution(topology, glasses);
            if (!AnchorSplit.IsUltrawideSignal(r))
            {
                return $"The glasses send {glasses.Resolution} — UltraWide is Off. For Glasses anchor set Spatial Screen → UltraWide Mode to 32:9, 16:18 or 21:9 in the glasses menu.";
            }

            string name = r.Height > r.Width ? "16:18" : (double)r.Width / r.Height > 3 ? "32:9" : "21:9";
            var split = AnchorSplit.Split(r, screenCount, gapPixels, aspect);
            string scaled = glasses.Resolution == r ? "" : $" Windows runs them at {glasses.Resolution}; the workspace switches to {r}.";
            return $"The glasses send {name} ({r}) → {split.Count} screen(s) of {split[0].Width}×{split[0].Height}.{scaled} Change UltraWide in the glasses menu; a running workspace adapts automatically.";
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return $"Could not read the displays: {ex.Message}";
        }
    }
}
