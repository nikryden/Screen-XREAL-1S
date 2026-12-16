using XrealScreen.Render.Capture;

namespace XrealScreen.Render.Tests;

public class MonitorLookupTests
{
    [Fact]
    public void MonitorForDevice_UnknownName_IsZero() =>
        Assert.Equal(IntPtr.Zero, MonitorCapture.MonitorForDevice(@"\\.\NO-SUCH-DISPLAY"));

    [Fact]
    public void MonitorForDevice_FindsADisplayWhenOneExists()
    {
        // Monitors are numbered from DISPLAY1; on a desktop with a monitor one of the first few resolves.
        IntPtr primary = MonitorCapture.MonitorAt(0, 0);
        if (primary == IntPtr.Zero)
        {
            Assert.Skip("no desktop monitor (headless)");
        }

        var found = Enumerable.Range(1, 64).Select(n => MonitorCapture.MonitorForDevice($@"\\.\DISPLAY{n}")).Where(h => h != IntPtr.Zero).ToList();
        Assert.Contains(primary, found);
        Assert.Contains(primary, Enumerable.Range(1, 64).Select(n => MonitorCapture.MonitorForDevice($@"\\.\display{n}"))); // case-insensitive
    }
}
