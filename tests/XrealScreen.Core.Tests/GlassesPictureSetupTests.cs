using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Workspace;

namespace XrealScreen.Core.Tests;

/// <summary>Mode lists as the XREAL 1S offers them per OSD UltraWide setting (xreal-1s-hardware.md, [verified-hw] 2026-09-26).</summary>
public class GlassesPictureSetupTests
{
    private static List<DisplayMode> Modes(params (int W, int H, int[] Hz)[] list) =>
        [.. list.SelectMany(m => m.Hz.Select(hz => new DisplayMode(new Resolution(m.W, m.H), hz, 32)))];

    private static readonly List<DisplayMode> UltraWideOff = Modes((1920, 1200, [60, 90, 120]), (1920, 1080, [60, 90, 120]), (1600, 1200, [60, 90, 120]));
    private static readonly List<DisplayMode> UltraWide32x9 = Modes((3840, 1080, [60]), (3520, 990, [60]), (1920, 1080, [60]));
    private static readonly List<DisplayMode> UltraWide21x9 = Modes((2560, 1080, [60, 90]), (2310, 990, [60, 90]), (1920, 1080, [60, 90]));
    private static readonly List<DisplayMode> UltraWide16x18 = Modes((1920, 2160, [60]), (1920, 1200, [60]), (1920, 1080, [60]));

    [Fact]
    public void HeadTracking_UltraWideOff_Is1920x1200At120()
    {
        var choice = GlassesPictureSetup.Choose(glassesAnchor: false, UltraWideOff);
        Assert.Equal(PictureSetupProblem.None, choice.Problem);
        Assert.Equal(new DisplayMode(new Resolution(1920, 1200), 120, 32), choice.Mode);
    }

    [Fact]
    public void HeadTracking_NeverTakesTheUltraWideModes()
    {
        foreach (var modes in new[] { UltraWide32x9, UltraWide21x9, UltraWide16x18 })
        {
            var choice = GlassesPictureSetup.Choose(glassesAnchor: false, modes);
            Assert.Null(choice.Mode);
            Assert.Equal(PictureSetupProblem.UltraWideOnInGlasses, choice.Problem);
        }
    }

    [Theory]
    [InlineData(32, 3840, 1080, 60)]
    [InlineData(21, 2560, 1080, 90)]
    [InlineData(16, 1920, 2160, 60)]
    public void Anchor_TakesTheNativeUltraWideMode(int osd, int w, int h, int hz)
    {
        var modes = osd switch { 32 => UltraWide32x9, 21 => UltraWide21x9, _ => UltraWide16x18 };
        var choice = GlassesPictureSetup.Choose(glassesAnchor: true, modes);
        Assert.Equal(new DisplayMode(new Resolution(w, h), hz, 32), choice.Mode);
    }

    [Fact]
    public void Anchor_UltraWideOff_AsksForTheGlassesMenu()
    {
        var choice = GlassesPictureSetup.Choose(glassesAnchor: true, UltraWideOff);
        Assert.Null(choice.Mode);
        Assert.Equal(PictureSetupProblem.UltraWideOffInGlasses, choice.Problem);
    }

    [Fact]
    public void NoModes_IsReported() =>
        Assert.Equal(PictureSetupProblem.NoModes, GlassesPictureSetup.Choose(false, []).Problem);

    [Fact]
    public void PrefersThirtyTwoBitModes()
    {
        var modes = new List<DisplayMode> { new(new Resolution(1920, 1200), 120, 16), new(new Resolution(1920, 1200), 90, 32) };
        Assert.Equal(32, GlassesPictureSetup.Choose(false, modes).Mode!.Value.BitsPerPixel);
    }
}
