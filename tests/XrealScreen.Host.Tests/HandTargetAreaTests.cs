using System.Drawing;
using XrealScreen.Core.Abstractions;
using XrealScreen.Core.Workspace;
using XrealScreen.Host.Hands;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Tests;

public class HandTargetAreaTests
{
    private static DisplayMonitor Monitor(string gdi, int w, int h, int x, string edid = "DEL", int product = 0x1234) =>
        new(gdi, gdi, edid, product, gdi, new Resolution(w, h), x, 0, 60, false, "HDMI", 1, 1);

    private static readonly DisplayMonitor Glasses = Monitor("G", 3840, 1080, 0, edid: "MRG", product: 0x4102);

    [Fact]
    public void NoWorkspace_IsTheGlassesMonitor()
    {
        var area = HandTargetArea.Resolve([Monitor("D", 2560, 1440, -2560), Glasses], [], screensMoveWithHead: false, out _);
        Assert.Equal(new Rectangle(0, 0, 3840, 1080), area);
    }

    [Fact]
    public void GlassesAnchor_IsAllVirtualScreensTogether()
    {
        var monitors = new[] { Glasses, Monitor("V1", 1280, 720, 3840), Monitor("V2", 1280, 720, 5120), Monitor("V3", 1280, 720, 6400) };
        var area = HandTargetArea.Resolve(monitors, ["V1", "", "v3"], screensMoveWithHead: false, out _);
        Assert.Equal(new Rectangle(3840, 0, 3840, 720), area);
    }

    [Fact]
    public void AppHeadTracking_HasNoArea()
    {
        var monitors = new[] { Glasses, Monitor("V1", 1920, 1080, 3840) };
        Assert.Null(HandTargetArea.Resolve(monitors, ["V1"], screensMoveWithHead: true, out string reason));
        Assert.Contains("head tracking", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoGlasses_HasNoArea()
    {
        Assert.Null(HandTargetArea.Resolve([Monitor("D", 1920, 1080, 0)], [], screensMoveWithHead: false, out string reason));
        Assert.NotEmpty(reason);
    }

    [Fact]
    public void LoadUsable_OnlyAGoodCalibrationForThisCamera()
    {
        string path = Path.Combine(Path.GetTempPath(), $"xrs-hand-cal-{Guid.NewGuid():N}.json");
        try
        {
            var colour = HandCamera.FrameSize(HandCameraKind.Colour);
            var store = new HandCalibrationStore(path);
            Assert.Null(HandCalibrationRun.LoadUsable(store, colour));

            // screen corners map well inside the 1280×720 picture
            var points = HandCalibrationRun.Targets.Select(t => new CalibrationPoint((float)(340 + (t.U * 600)), (float)(210 + (t.V * 300)), t.U, t.V)).ToList();
            var fit = HandCalibration.Fit(points);
            store.Save(new HandCalibrationStore.Saved(fit, 0.01, DateTimeOffset.Now, 5, colour.Width, colour.Height));
            Assert.NotNull(HandCalibrationRun.LoadUsable(store, colour));
            Assert.Null(HandCalibrationRun.LoadUsable(store, HandCamera.FrameSize(HandCameraKind.Grayscale)));

            store.Save(new HandCalibrationStore.Saved(fit, HandCalibrationRun.MaxError + 0.01, DateTimeOffset.Now, 5, colour.Width, colour.Height));
            Assert.Null(HandCalibrationRun.LoadUsable(store, colour));

            // a file from before 2026-11-28 has no camera size: it was made for the grayscale feed
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"CameraWidth\": 1280,", "").Replace("\"CameraHeight\": 720", "\"X\": 0"));
            Assert.Equal(504, store.Load()?.CameraWidth);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
