using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace XrealScreen.Host.Hands;

/// <summary>
/// Draws hand outlines on top of everything in the target area (glasses monitor, or the virtual screens of a Glasses
/// anchor workspace, which the glasses show by capture). One click-through, never-activated, per-pixel-alpha window per
/// hand, sized to the hand, so a frame moves about 1 MB instead of a whole screen. Runs on its own UI thread; all public
/// methods may be called from any thread, and only the newest hands are drawn when frames come faster than drawing.
/// </summary>
public sealed partial class HandOverlay : IDisposable
{
    private const int MaxHands = 2;
    private readonly Rectangle _area;
    private readonly Control _invoker;
    private readonly LayerForm[] _layers;
    private IReadOnlyList<HandOutline>? _pending;
    private int _posted;
    private long _lastTopMost;
    private volatile bool _disposed;

    private HandOverlay(Rectangle area, Control invoker, LayerForm[] layers)
    {
        _area = area;
        _invoker = invoker;
        _layers = layers;
    }

    /// <summary>Opens the (still empty) overlay over <paramref name="area"/> in virtual-desktop pixels.</summary>
    public static HandOverlay Open(Rectangle area)
    {
        HandOverlay? overlay = null;
        Exception? error = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                _ = SetThreadDpiAwarenessContext(PerMonitorAwareV2); // pixels, not scaled units, on every monitor
                var invoker = new Control();
                _ = invoker.Handle; // BeginInvoke needs it
                var layers = Enumerable.Range(0, MaxHands).Select(_ => new LayerForm(area.Location)).ToArray();
                foreach (var layer in layers)
                {
                    _ = layer.Handle; // create the windows on this thread now
                }

                overlay = new HandOverlay(area, invoker, layers);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ExternalException)
            {
                error = ex;
            }
            finally
            {
                ready.Set();
            }

            if (overlay is not null)
            {
                Application.Run();
            }
        })
        { IsBackground = true, Name = "Hand overlay" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
        return overlay ?? throw new InvalidOperationException("Hand overlay did not open: " + error?.Message, error);
    }

    /// <summary>Shows these hands (an empty list hides them).</summary>
    public void Show(IReadOnlyList<HandOutline> hands)
    {
        ArgumentNullException.ThrowIfNull(hands);
        Volatile.Write(ref _pending, hands);
        if (Interlocked.Exchange(ref _posted, 1) == 0 && !_disposed)
        {
            try
            {
                _invoker.BeginInvoke(Draw);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // closing
            }
        }
    }

    public void Clear() => Show([]);

    private void Draw()
    {
        Interlocked.Exchange(ref _posted, 0);
        if (_disposed || Interlocked.Exchange(ref _pending, null) is not { } hands)
        {
            return;
        }

        // the glasses presenter is top-most too: stay above it (cheap, once a second)
        bool raise = Environment.TickCount64 - _lastTopMost > 1000;
        if (raise)
        {
            _lastTopMost = Environment.TickCount64;
        }

        for (int i = 0; i < _layers.Length; i++)
        {
            Point at = default;
            using var bitmap = i < hands.Count ? HandOutlineRenderer.Draw(hands[i], _area, out at) : null;
            if (bitmap is null)
            {
                _layers[i].HideLayer();
            }
            else
            {
                _layers[i].ShowLayer(bitmap, at, raise);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _invoker.Invoke(() =>
            {
                foreach (var layer in _layers)
                {
                    layer.Close();
                    layer.Dispose();
                }

                _invoker.Dispose();
                Application.ExitThread();
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // the UI thread is already gone
        }
    }

    /// <summary>One hand's window: layered (per-pixel alpha), transparent to the mouse, never activated, top-most.</summary>
    private sealed class LayerForm : Form
    {
        private bool _shown;

        public LayerForm(Point at)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(at, new Size(1, 1));
            Text = "XrealScreen hands";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow | WsExTopMost;
                return cp;
            }
        }

        public void ShowLayer(Bitmap bitmap, Point at, bool raise)
        {
            nint screen = GetDC(0);
            nint memory = CreateCompatibleDC(screen);
            nint hbitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            nint old = SelectObject(memory, hbitmap);
            try
            {
                var size = new NativeSize(bitmap.Width, bitmap.Height);
                var dst = new NativePoint(at.X, at.Y);
                var src = new NativePoint(0, 0);
                var blend = new BlendFunction { BlendOp = AcSrcOver, SourceConstantAlpha = 255, AlphaFormat = AcSrcAlpha };
                _ = UpdateLayeredWindow(Handle, screen, ref dst, ref size, memory, ref src, 0, ref blend, UlwAlpha);
            }
            finally
            {
                _ = SelectObject(memory, old);
                _ = DeleteObject(hbitmap);
                _ = DeleteDC(memory);
                _ = ReleaseDC(0, screen);
            }

            if (!_shown || raise)
            {
                _ = SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
                _shown = true;
            }
        }

        public void HideLayer()
        {
            if (_shown)
            {
                _ = ShowWindow(Handle, SwHide);
                _shown = false;
            }
        }
    }

    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int UlwAlpha = 2;
    private const byte AcSrcOver = 0;
    private const byte AcSrcAlpha = 1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwHide = 0;
    private static readonly nint HwndTopMost = -1;
    private static readonly nint PerMonitorAwareV2 = -4;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Cx, int Cy);

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref NativePoint pptDst, ref NativeSize psize, nint hdcSrc, ref NativePoint pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint hdc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmdShow);

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint hdc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);
}
