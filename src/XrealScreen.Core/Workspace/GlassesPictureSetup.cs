using XrealScreen.Core.Abstractions;

namespace XrealScreen.Core.Workspace;

/// <summary>Why <see cref="GlassesPictureSetup.Choose"/> found no picture mode to send.</summary>
public enum PictureSetupProblem
{
    None,

    /// <summary>Windows reports no modes for the glasses.</summary>
    NoModes,

    /// <summary>Glasses anchor needs UltraWide 32:9, 21:9 or 16:18, but the glasses OSD has UltraWide Off.</summary>
    UltraWideOffInGlasses,

    /// <summary>App head tracking needs UltraWide Off (120 Hz), but the glasses OSD has an UltraWide mode on.</summary>
    UltraWideOnInGlasses,
}

/// <summary>The mode to send, or the reason there is none.</summary>
public readonly record struct PictureSetupChoice(DisplayMode? Mode, PictureSetupProblem Problem);

/// <summary>
/// The Windows picture mode each workspace type wants from the glasses (ADR-0010).
/// The glasses change their mode list with the OSD UltraWide setting, and that setting is not on the USB link,
/// so only a mode the current OSD setting offers can be chosen:
/// glasses anchor = the largest ultrawide mode (3840×1080 in 32:9, 2560×1080 in 21:9, 1920×2160 in 16:18);
/// app head tracking = UltraWide Off, the largest normal mode at the highest rate (1920×1200 @ 120 Hz on the 1S).
/// </summary>
public static class GlassesPictureSetup
{
    public static PictureSetupChoice Choose(bool glassesAnchor, IReadOnlyList<DisplayMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        var usable = modes.Where(m => m.BitsPerPixel == 32).ToList();
        if (usable.Count == 0)
        {
            usable = [.. modes];
        }

        if (usable.Count == 0)
        {
            return new(null, PictureSetupProblem.NoModes);
        }

        // In an UltraWide OSD mode the native (largest) mode is ultrawide; with UltraWide Off it is 1920×1200.
        var largest = usable.MaxBy(Area);
        bool osdUltraWide = AnchorSplit.IsUltrawideSignal(largest.Resolution);
        if (glassesAnchor != osdUltraWide)
        {
            return new(null, glassesAnchor ? PictureSetupProblem.UltraWideOffInGlasses : PictureSetupProblem.UltraWideOnInGlasses);
        }

        var best = usable
            .Where(m => m.Resolution == largest.Resolution)
            .OrderByDescending(m => m.RefreshHz)
            .ThenByDescending(m => m.BitsPerPixel)
            .First();
        return new(best, PictureSetupProblem.None);
    }

    /// <summary>
    /// The glasses' native (largest) resolution, which tells the OSD UltraWide setting even when Windows runs
    /// them at a smaller mode (for example 2048×1080 while 32:9 is on, [verified-hw] 2026-11-28). Null without modes.
    /// </summary>
    public static Resolution? NativeResolution(IReadOnlyList<DisplayMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        var usable = modes.Where(m => m.BitsPerPixel == 32).ToList();
        var pool = usable.Count > 0 ? usable : modes;
        return pool.Count == 0 ? null : pool.MaxBy(Area).Resolution;
    }

    /// <summary>True when the monitor already runs <paramref name="mode"/> (refresh within 1 Hz).</summary>
    public static bool IsCurrent(DisplayMonitor glasses, DisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(glasses);
        return glasses.Resolution == mode.Resolution && Math.Abs(glasses.RefreshHz - mode.RefreshHz) <= 1;
    }

    private static long Area(DisplayMode m) => (long)m.Resolution.Width * m.Resolution.Height;
}
