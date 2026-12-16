using XrealScreen.Core.Abstractions;
using XrealScreen.Display;

namespace XrealScreen.Host;

/// <summary>
/// Brings windows back to the desk monitor when the workspace stops, so none are lost off-screen.
/// Idea from the fork nielsver/XrealScreen (commit ab69c61); our own code.
/// </summary>
internal static class DeskWindows
{
    /// <summary>Before the virtual screens are removed: moves their windows onto the home monitor, keeping their offset.</summary>
    public static int ReturnFromVirtualScreens(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyCollection<string> virtualGdiNames)
    {
        if (virtualGdiNames.Count == 0 || DeskPlacement.HomeMonitor(monitors, virtualGdiNames) is not { } home)
        {
            return 0;
        }

        int moved = 0;
        foreach (var screen in monitors.Where(m => virtualGdiNames.Contains(m.GdiDeviceName, StringComparer.OrdinalIgnoreCase)))
        {
            try
            {
                moved += WindowMover.MoveWindows(DeskPlacement.Bounds(screen), DeskPlacement.Bounds(home));
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Window enumeration failed for this screen; the rescue after the restore still runs.
            }
        }

        return moved;
    }

    /// <summary>Ctrl+Alt+1…6: moves the foreground window onto virtual screen <paramref name="number"/>.</summary>
    /// <returns>The moved window's title, or null when nothing was moved.</returns>
    public static string? SendForegroundTo(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<string> virtualGdiNames, int number) =>
        number >= 1 && DeskPlacement.ScreenTarget(monitors, virtualGdiNames, number) is { } target
            ? WindowMover.MoveForegroundWindow(DeskPlacement.Bounds(target))
            : null;

    /// <summary>Ctrl+Alt+0: puts the cursor in the centre of the middle virtual screen (back into the glasses).</summary>
    public static bool CursorToGlasses(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<string> virtualGdiNames) =>
        DeskPlacement.ScreenTarget(monitors, virtualGdiNames, 0) is { } middle
        && WindowMover.CenterCursorOn(DeskPlacement.Bounds(middle));

    /// <summary>After the layout is restored: parks windows whose centre is on no monitor onto the home monitor.</summary>
    public static int RescueStrays(IReadOnlyList<DisplayMonitor> monitors)
    {
        if (DeskPlacement.HomeMonitor(monitors, []) is not { } home)
        {
            return 0;
        }

        try
        {
            return WindowMover.RescueOffScreen(DeskPlacement.Bounds(home), monitors.Select(DeskPlacement.Bounds).ToList());
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }
}
