namespace XrealScreen.Render.Presenter;

/// <summary>
/// The presenter's main-row hotkeys: Ctrl+Alt+R recenter, Ctrl+Alt+Q stop, Ctrl+Alt+Plus closer, Ctrl+Alt+Minus
/// farther. Only the left Alt counts: AltGr (right Alt, which Windows reports as Ctrl+Alt) types \ on Plus in
/// Swedish and @ on Q in German, and RegisterHotKey cannot tell the two apart. The numpad keys have no AltGr
/// character and stay on RegisterHotKey.
/// </summary>
public static class PresenterKeys
{
    /// <summary>Virtual keys of the main-row hotkeys.</summary>
    public const int VkR = 0x52, VkQ = 0x51, VkOemPlus = 0xBB, VkOemMinus = 0xBD;

    /// <summary>The hotkey for a key press, or null when the key is not ours and must reach the app as usual.</summary>
    public static PresenterKey? Match(int virtualKey, bool ctrl, bool leftAlt, bool rightAlt, bool shift, bool win)
    {
        if (!ctrl || !leftAlt || rightAlt || shift || win)
        {
            return null;
        }

        return virtualKey switch
        {
            VkR => PresenterKey.Recenter,
            VkQ => PresenterKey.Stop,
            VkOemPlus => PresenterKey.Closer,
            VkOemMinus => PresenterKey.Farther,
            _ => null,
        };
    }

    /// <summary>True for keys that act once per press (no auto-repeat), like RegisterHotKey's MOD_NOREPEAT.</summary>
    public static bool IsOncePerPress(PresenterKey key) => key is PresenterKey.Recenter or PresenterKey.Stop;
}

/// <summary>A presenter hotkey.</summary>
public enum PresenterKey
{
    Recenter,
    Stop,
    Closer,
    Farther,
}
