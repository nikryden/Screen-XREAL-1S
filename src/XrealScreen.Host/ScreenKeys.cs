namespace XrealScreen.Host;

/// <summary>
/// The screen hotkeys while a workspace runs: Ctrl+Alt+1…6 sends the active window to that virtual screen,
/// Ctrl+Alt+0 moves the cursor to the middle virtual screen. Only the left Alt counts: AltGr (right Alt, which Windows
/// reports as Ctrl+Alt) types @ £ $ € } on these keys in Swedish and other layouts and must pass through.
/// Idea from the fork nielsver/XrealScreen (Display/ScreenDesk.cs); our own code.
/// </summary>
public static class ScreenKeys
{
    /// <summary>Highest screen number with a hotkey.</summary>
    public const int MaxScreen = 6;

    /// <summary>Key 0 on the top row (VK_0); 1…9 follow.</summary>
    public const int VirtualKey0 = 0x30;

    /// <summary>
    /// The hotkey number for a key press: 0 = cursor to the middle virtual screen, 1…<paramref name="screenCount"/> = that screen.
    /// Null when the key is not ours and must reach the app as usual.
    /// </summary>
    public static int? Match(int virtualKey, bool ctrl, bool leftAlt, bool rightAlt, bool shift, bool win, int screenCount)
    {
        if (!ctrl || !leftAlt || rightAlt || shift || win)
        {
            return null;
        }

        int number = virtualKey - VirtualKey0;
        return number >= 0 && number <= Math.Min(screenCount, MaxScreen) ? number : null;
    }
}
