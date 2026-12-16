using System.Runtime.InteropServices;
using XrealScreen.Host;

namespace XrealScreen.App.Tray;

/// <summary>
/// Ctrl+Alt+0…6 while a workspace runs (<see cref="ScreenKeys"/>). A low-level keyboard hook instead of
/// RegisterHotKey, because RegisterHotKey cannot tell AltGr from Ctrl+Alt and would swallow @ £ $ € } in
/// Swedish and other layouts. The hook runs on its own thread with its own message loop, so typing never
/// waits for the UI thread; <see cref="Pressed"/> is raised on that thread and must return quickly.
/// </summary>
public sealed unsafe partial class ScreenKeyHook : IDisposable
{
    private static ScreenKeyHook? s_current;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private int _swallowKeyUp = -1;
    private volatile int _screenCount;

    public ScreenKeyHook(int screenCount)
    {
        _screenCount = screenCount;
        s_current = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "XrealScreen screen keys" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    /// <summary>0 = cursor to the middle virtual screen, 1…6 = send the active window to that screen. Raised on the hook thread.</summary>
    public event Action<int>? Pressed;

    /// <summary>False when Windows refused the hook.</summary>
    public bool Installed { get; private set; }

    /// <summary>Number of virtual screens; Ctrl+Alt+ a higher digit passes through to the app.</summary>
    public int ScreenCount
    {
        get => _screenCount;
        set => _screenCount = value;
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        nint hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
        Installed = hook != 0;
        _ready.Set();
        if (hook == 0)
        {
            return;
        }

        try
        {
            MSG msg;
            while (GetMessageW(&msg, 0, 0, 0) > 0)
            {
                // Nothing to dispatch: the loop only keeps the hook alive until WM_QUIT.
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint HookProc(int code, nint wParam, nint lParam)
    {
        var self = s_current;
        if (code >= 0 && self is not null)
        {
            var key = (KBDLLHOOKSTRUCT*)lParam;
            int vk = (int)key->VkCode;
            bool down = wParam is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool up = wParam is WM_KEYUP or WM_SYSKEYUP;
            if (up && vk == self._swallowKeyUp)
            {
                self._swallowKeyUp = -1;
                return 1;
            }

            if (down && ScreenKeys.Match(
                    vk,
                    ctrl: IsDown(VK_LCONTROL) || IsDown(VK_RCONTROL),
                    leftAlt: IsDown(VK_LMENU),
                    rightAlt: IsDown(VK_RMENU),
                    shift: IsDown(VK_LSHIFT) || IsDown(VK_RSHIFT),
                    win: IsDown(VK_LWIN) || IsDown(VK_RWIN),
                    self._screenCount) is { } number)
            {
                // A swallowed key never updates the key state, so auto-repeat shows as a second down before the up.
                bool repeat = self._swallowKeyUp == vk;
                self._swallowKeyUp = vk;
                if (!repeat)
                {
                    self.Pressed?.Invoke(number);
                }

                return 1;
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (ReferenceEquals(s_current, this))
        {
            s_current = null;
        }

        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private const int WH_KEYBOARD_LL = 13;
    private const nint WM_KEYDOWN = 0x0100;
    private const nint WM_KEYUP = 0x0101;
    private const nint WM_SYSKEYDOWN = 0x0104;
    private const nint WM_SYSKEYUP = 0x0105;
    private const uint WM_QUIT = 0x0012;
    private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int idHook, delegate* unmanaged[Stdcall]<int, nint, nint, nint> proc, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int vk);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint msg, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);
}
