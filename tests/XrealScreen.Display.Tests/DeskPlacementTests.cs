using System.Drawing;
using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Workspace;

namespace XrealScreen.Display.Tests;

public class DeskPlacementTests
{
    private static DisplayMonitor Monitor(string gdi, int w, int h, int x, bool primary = false, string edid = "DEL", int product = 0x1234) =>
        new(gdi, gdi, edid, product, gdi, new Resolution(w, h), x, 0, 60, primary, "HDMI", 1, 1);

    [Fact]
    public void HomeMonitor_PrefersThePrimaryDesk()
    {
        var monitors = new[] { Monitor("A", 3840, 2160, 0), Monitor("B", 1920, 1080, 3840, primary: true) };
        Assert.Equal("B", DeskPlacement.HomeMonitor(monitors, [])?.GdiDeviceName);
    }

    [Fact]
    public void HomeMonitor_SkipsVirtualPrimaryAndGlasses_ThenTakesTheLargest()
    {
        var monitors = new[]
        {
            Monitor("V1", 1920, 1080, 0, primary: true),
            Monitor("G", 3840, 1080, 1920, edid: "MRG", product: 0x4102),
            Monitor("S", 1920, 1080, 5760),
            Monitor("L", 2560, 1440, 7680),
        };
        Assert.Equal("L", DeskPlacement.HomeMonitor(monitors, ["V1"])?.GdiDeviceName);
        Assert.Null(DeskPlacement.HomeMonitor([monitors[0], monitors[1]], ["v1"]));
    }

    [Theory]
    [InlineData(100, 100, true)]     // on the desk
    [InlineData(1800, 100, true)]    // centre on the second monitor
    [InlineData(-900, 100, false)]   // centre left of every monitor
    [InlineData(100, 2000, false)]   // below
    public void CenterIsInside(int x, int y, bool expected)
    {
        Rectangle[] areas = [new(0, 0, 1920, 1080), new(1920, 0, 1920, 1080)];
        Assert.Equal(expected, DeskPlacement.CenterIsInside(new Rectangle(x, y, 800, 600), areas));
    }

    [Fact]
    public void ParkOn_CentresAndShrinksToFit()
    {
        var desk = new Rectangle(-1920, 0, 1920, 1080);
        Assert.Equal(new Rectangle(-1360, 240, 800, 600), DeskPlacement.ParkOn(new Rectangle(5000, 5000, 800, 600), desk));
        Assert.Equal(desk, DeskPlacement.ParkOn(new Rectangle(0, 0, 4000, 3000), desk));
    }

    [Fact]
    public void ScreenTarget_NumbersFollowScreenOrder_ZeroIsTheMiddleScreen()
    {
        var monitors = new[]
        {
            Monitor("V2", 1920, 1080, 0, primary: true),
            Monitor("D", 2560, 1440, 1920),
            Monitor("V1", 1920, 1080, 4480),
        };
        string[] names = ["v1", "V2"];
        Assert.Equal("V1", DeskPlacement.ScreenTarget(monitors, names, 1)?.GdiDeviceName);
        Assert.Equal("V2", DeskPlacement.ScreenTarget(monitors, names, 2)?.GdiDeviceName);
        Assert.Equal("V1", DeskPlacement.ScreenTarget(monitors, names, 0)?.GdiDeviceName); // left of the two middle ones
        Assert.Equal("V2", DeskPlacement.ScreenTarget([.. monitors, Monitor("V3", 1920, 1080, 6400)], ["V1", "V2", "V3"], 0)?.GdiDeviceName);
    }

    [Fact]
    public void ScreenTarget_NullForMissingOrDetachedScreens()
    {
        var monitors = new[] { Monitor("D", 1920, 1080, 0, primary: true), Monitor("V2", 1920, 1080, 1920) };
        string[] names = ["", "V2"]; // screen 1 not attached
        Assert.Null(DeskPlacement.ScreenTarget(monitors, names, 1));
        Assert.Null(DeskPlacement.ScreenTarget(monitors, names, 3));
        Assert.Null(DeskPlacement.ScreenTarget(monitors, names, -1));
        Assert.Equal("V2", DeskPlacement.ScreenTarget(monitors, names, 0)?.GdiDeviceName); // only attached screen
        Assert.Null(DeskPlacement.ScreenTarget(monitors, ["", ""], 0));
    }
}
