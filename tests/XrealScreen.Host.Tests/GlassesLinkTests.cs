using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Workspace;

namespace XrealScreen.Host.Tests;

public class GlassesLinkTests
{
    private static DisplayMonitor Glasses(int w, int h, double hz) =>
        new(@"\\.\DISPLAY2", "XREAL 1S", "MRG", 0x4102, "path", new Resolution(w, h), 0, 0, hz, false, "DisplayPort", 1, 1);

    [Theory]
    [InlineData(true, true, "Glasses connected")]
    [InlineData(true, false, "Picture connected, data link not reachable")]
    [InlineData(false, true, "Data link connected, no picture")]
    [InlineData(false, false, "Glasses not connected")]
    public void Summarize_NamesTheMissingHalf(bool picture, bool data, string title) =>
        Assert.Equal(title, GlassesLink.Summarize(picture, data));

    [Fact]
    public void DescribeChoice_CurrentMode_IsOk()
    {
        var mode = new DisplayMode(new Resolution(1920, 1200), 120, 32);
        var item = GlassesLink.DescribeChoice(new PictureSetupChoice(mode, PictureSetupProblem.None), Glasses(1920, 1200, 119.9), glassesAnchor: false);
        Assert.Equal(GlassesCheckState.Ok, item.State);
    }

    [Fact]
    public void DescribeChoice_OtherMode_SaysWhatSendSetupAsksFor()
    {
        var mode = new DisplayMode(new Resolution(1920, 1200), 120, 32);
        var item = GlassesLink.DescribeChoice(new PictureSetupChoice(mode, PictureSetupProblem.None), Glasses(1920, 1080, 60), glassesAnchor: false);
        Assert.Equal(GlassesCheckState.Warning, item.State);
        Assert.Contains("1920×1200 @ 120 Hz", item.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeChoice_UltraWideOn_ForHeadTracking_PointsToTheGlassesMenu()
    {
        var item = GlassesLink.DescribeChoice(new PictureSetupChoice(null, PictureSetupProblem.UltraWideOnInGlasses), Glasses(3840, 1080, 60), glassesAnchor: false);
        Assert.Equal(GlassesCheckState.Warning, item.State);
        Assert.Contains("UltraWide Off", item.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void OsdHint_FollowsTheWorkspaceType()
    {
        Assert.Contains("Anchor", GlassesLink.OsdHint(true), StringComparison.Ordinal);
        Assert.Contains("Stabilizer off", GlassesLink.OsdHint(false), StringComparison.Ordinal);
    }
}
