using System.Drawing;
using XrealScreen.Core.Abstractions;

namespace XrealScreen.Display;

/// <summary>
/// Where windows go when the workspace stops: the "home" desk monitor and how a lost window is parked there.
/// Idea from the fork nielsver/XrealScreen (commit ab69c61); our own code.
/// </summary>
public static class DeskPlacement
{
    /// <summary>
    /// The physical monitor windows return to: the primary unless it is excluded (a virtual screen made primary)
    /// or the glasses, else the largest remaining monitor. Null when none is left.
    /// </summary>
    public static DisplayMonitor? HomeMonitor(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyCollection<string> excludedGdiNames)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(excludedGdiNames);
        var candidates = monitors
            .Where(m => !excludedGdiNames.Contains(m.GdiDeviceName, StringComparer.OrdinalIgnoreCase) && GlassesDisplayLocator.Identify(m) is null)
            .ToList();
        return candidates.FirstOrDefault(m => m.IsPrimary)
            ?? candidates.OrderByDescending(m => (long)m.Resolution.Width * m.Resolution.Height).FirstOrDefault();
    }

    /// <summary>
    /// Target of the screen hotkeys: 1…n = that virtual screen (<paramref name="virtualGdiNames"/> in screen order,
    /// empty for one that is not attached), 0 = the middle attached screen (straight ahead in the glasses; the left
    /// of the two middle ones for an even count; user's choice 2026-11-28). Null when there is no such monitor.
    /// Idea from the fork nielsver/XrealScreen (Display/ScreenDesk.cs); our own code.
    /// </summary>
    public static DisplayMonitor? ScreenTarget(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<string> virtualGdiNames, int number)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(virtualGdiNames);
        if (number == 0)
        {
            var attached = virtualGdiNames.Where(n => n.Length > 0).ToList();
            return attached.Count == 0
                ? null
                : monitors.FirstOrDefault(m => string.Equals(m.GdiDeviceName, attached[(attached.Count - 1) / 2], StringComparison.OrdinalIgnoreCase));
        }

        if (number < 1 || number > virtualGdiNames.Count || virtualGdiNames[number - 1].Length == 0)
        {
            return null;
        }

        return monitors.FirstOrDefault(m => string.Equals(m.GdiDeviceName, virtualGdiNames[number - 1], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Centre point of a rectangle.</summary>
    public static Point Center(Rectangle area) => new(area.X + (area.Width / 2), area.Y + (area.Height / 2));

    /// <summary>Desktop rectangle of a monitor.</summary>
    public static Rectangle Bounds(DisplayMonitor monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return new Rectangle(monitor.X, monitor.Y, monitor.Resolution.Width, monitor.Resolution.Height);
    }

    /// <summary>True when the centre of <paramref name="window"/> is on one of <paramref name="areas"/>.</summary>
    public static bool CenterIsInside(Rectangle window, IReadOnlyList<Rectangle> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        var center = new Point(window.X + (window.Width / 2), window.Y + (window.Height / 2));
        return areas.Any(a => a.Contains(center));
    }

    /// <summary>A lost window centred on <paramref name="desk"/>, shrunk to fit when larger.</summary>
    public static Rectangle ParkOn(Rectangle window, Rectangle desk)
    {
        int width = Math.Clamp(window.Width, 1, Math.Max(1, desk.Width));
        int height = Math.Clamp(window.Height, 1, Math.Max(1, desk.Height));
        return new Rectangle(desk.X + ((desk.Width - width) / 2), desk.Y + ((desk.Height - height) / 2), width, height);
    }
}
