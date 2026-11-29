using System.Drawing;
using XrealScreen.Core.Abstractions;
using XrealScreen.Display;

namespace XrealScreen.Host.Hands;

/// <summary>Which screen area hand control points into (virtual-desktop pixels).</summary>
public static class HandTargetArea
{
    /// <summary>
    /// A running Glasses anchor workspace: the virtual screens together (they are 1:1 in the glasses picture; the gaps
    /// between them are a few pixels). No workspace: the glasses monitor. App head tracking: none, because the screens
    /// move in the picture as the head turns, so a fixed hand-to-screen mapping does not fit.
    /// </summary>
    /// <param name="virtualScreens">GDI names of the running workspace's screens (empty when none runs; empty name = not attached).</param>
    /// <returns>The area, or null with <paramref name="reason"/> saying why.</returns>
    public static Rectangle? Resolve(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<string> virtualScreens, bool screensMoveWithHead, out string reason)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(virtualScreens);
        reason = string.Empty;
        if (virtualScreens.Count > 0)
        {
            if (screensMoveWithHead)
            {
                reason = "Hand control does not work with an App head tracking workspace yet (the screens move with your head). Use Glasses anchor, or stop the workspace.";
                return null;
            }

            var screens = monitors
                .Where(m => virtualScreens.Contains(m.GdiDeviceName, StringComparer.OrdinalIgnoreCase))
                .Select(DeskPlacement.Bounds)
                .ToList();
            if (screens.Count > 0)
            {
                return screens.Aggregate(Rectangle.Union);
            }
        }

        if (GlassesDisplayLocator.FindGlasses(monitors) is { } glasses)
        {
            return DeskPlacement.Bounds(glasses);
        }

        reason = "The glasses are not connected as a monitor.";
        return null;
    }
}
