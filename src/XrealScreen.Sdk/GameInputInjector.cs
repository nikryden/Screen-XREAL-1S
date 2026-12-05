using System.Diagnostics;
using System.Runtime.InteropServices;
using XrealScreen.Core.Gaming;

namespace XrealScreen.Sdk;

/// <summary>
/// Sends keys by scan code and mouse buttons with Win32 <c>SendInput</c> (ADR-0017). Scan codes are what
/// DirectInput games such as Skyrim read, whatever the keyboard layout. Like <see cref="MouseInjector"/>,
/// Windows refuses input into programs running as administrator unless this process is elevated too.
/// </summary>
public sealed partial class GameInputInjector : IGameInputSink
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFScanCode = 0x0008;

    private GameInputInjector()
    {
    }

    /// <summary>The system keyboard and mouse.</summary>
    public static GameInputInjector Instance { get; } = new();

    /// <inheritdoc />
    public bool Send(GameBinding binding, bool down)
    {
        if (binding.IsNone)
        {
            return true;
        }

        var input = new Input[1];
        if (binding.IsMouse)
        {
            uint flags = (binding.Button, down) switch
            {
                (GameMouseButton.Left, true) => 0x0002u,
                (GameMouseButton.Left, false) => 0x0004u,
                (GameMouseButton.Right, true) => 0x0008u,
                (GameMouseButton.Right, false) => 0x0010u,
                (GameMouseButton.Middle, true) => 0x0020u,
                _ => 0x0040u,
            };
            input[0] = new Input { Type = InputMouse, Union = new InputUnion { Mouse = new MouseInput { Flags = flags } } };
        }
        else
        {
            uint flags = KeyEventFScanCode | (down ? 0 : KeyEventFKeyUp);
            input[0] = new Input { Type = InputKeyboard, Union = new InputUnion { Keyboard = new KeyboardInput { Scan = binding.ScanCode, Flags = flags } } };
        }

        return SendInput(1, input, Marshal.SizeOf<Input>()) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
}

/// <summary>Which program has the focused window; cheap to call every loop (cached per window).</summary>
public static partial class ForegroundProgram
{
    private static nint _lastWindow;
    private static string _lastName = "";

    /// <summary>File name of the focused window's program, e.g. <c>SkyrimSE.exe</c>; empty when unknown.</summary>
    public static string Current()
    {
        nint window = GetForegroundWindow();
        if (window == _lastWindow)
        {
            return _lastName;
        }

        string name = "";
        if (window != 0 && GetWindowThreadProcessId(window, out uint pid) != 0)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                name = process.ProcessName + ".exe";
            }
            catch (ArgumentException)
            {
                // the program just exited
            }
            catch (InvalidOperationException)
            {
            }
        }

        _lastWindow = window;
        _lastName = name;
        return name;
    }

    /// <summary>True when <paramref name="executables"/> is empty or the focused program is one of them.</summary>
    public static bool IsAnyOf(IReadOnlyList<string> executables)
    {
        ArgumentNullException.ThrowIfNull(executables);
        if (executables.Count == 0)
        {
            return true;
        }

        string current = Current();
        foreach (string exe in executables)
        {
            if (string.Equals(exe, current, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
}
