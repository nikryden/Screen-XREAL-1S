using XrealScreen.Vision.Hands;

namespace XrealScreen.Vision.Tests;

/// <summary>Needs the converted models (tools/Convert-HandModels.ps1); skipped when they are missing.</summary>
public class HandTrackerTests
{
    [Fact]
    public void EmptyFrame_FindsNoHand_AndRunsThePalmDetector()
    {
        string? dir = ModelDirectory();
        if (dir is null)
        {
            Assert.Skip("Hand models not found (run tools/Convert-HandModels.ps1 or set XREALSCREEN_HAND_MODELS).");
        }

        using var tracker = new HandTracker(new HandTrackerOptions { ModelDirectory = dir });
        var frame = new byte[512 * 378];
        Array.Fill(frame, (byte)90);

        var result = tracker.Process(frame, 504, 378, 512, 0);

        Assert.Null(result);
        Assert.Equal(1, tracker.PalmRuns);
    }

    [Fact]
    public void TwoHands_NoHandInView_SearchesEveryFrame_AndReturnsAnEmptyList()
    {
        string? dir = ModelDirectory();
        if (dir is null)
        {
            Assert.Skip("Hand models not found (run tools/Convert-HandModels.ps1 or set XREALSCREEN_HAND_MODELS).");
        }

        using var tracker = new HandTracker(new HandTrackerOptions { ModelDirectory = dir, MaxHands = 2 });
        var frame = new byte[512 * 378];
        Array.Fill(frame, (byte)90);

        for (int i = 0; i < 3; i++)
        {
            Assert.Empty(tracker.ProcessHands(frame, 504, 378, 512, (ulong)i * 66_000_000));
        }

        Assert.Equal(3, tracker.PalmRuns);
        Assert.Equal(2, tracker.MaxHands);
        tracker.MaxHands = 5;
        Assert.Equal(2, tracker.MaxHands); // at most two
    }

    [Fact]
    public void UseGpuFalse_RunsOnTheCpu_AndGpuOrCpuGiveTheSameResult()
    {
        string? dir = ModelDirectory();
        if (dir is null)
        {
            Assert.Skip("Hand models not found (run tools/Convert-HandModels.ps1 or set XREALSCREEN_HAND_MODELS).");
        }

        using var cpu = new HandTracker(new HandTrackerOptions { ModelDirectory = dir, UseGpu = false });
        using var any = new HandTracker(new HandTrackerOptions { ModelDirectory = dir });
        var frame = new byte[512 * 378];
        Array.Fill(frame, (byte)90);

        Assert.False(cpu.OnGpu);
        Assert.Null(cpu.GpuError);
        Assert.True(any.OnGpu || any.GpuError is not null); // the graphics card, or a reason why not
        Assert.Equal(cpu.Process(frame, 504, 378, 512, 0) is null, any.Process(frame, 504, 378, 512, 0) is null);
    }

    [Fact]
    public void Lead_MovesTheRegionOnByHalfTheLastStep_AtMostAQuarterRegion()
    {
        var next = new RotatedRect(120, 100, 200, 0.3f);

        Assert.Equal(next, HandTracker.Lead(next, null, 0.5f)); // first frame: nothing to go on
        var slow = HandTracker.Lead(next, (100, 100), 0.5f);
        Assert.Equal(130, slow.CenterX, 3);
        Assert.Equal(100, slow.CenterY, 3);
        Assert.Equal(0.3f, slow.Rotation);
        var fast = HandTracker.Lead(next, (-280, 100), 0.5f); // 400 px in one frame: capped at 50 px
        Assert.Equal(170, fast.CenterX, 3);
    }

    [Fact]
    public void MissingModels_ThrowWithAHint()
    {
        var ex = Assert.Throws<FileNotFoundException>(() => new HandTracker(new HandTrackerOptions { ModelDirectory = Path.GetTempPath() + Guid.NewGuid() }));

        Assert.Contains("Convert-HandModels", ex.Message, StringComparison.Ordinal);
    }

    internal static string? ModelDirectory()
    {
        if (Environment.GetEnvironmentVariable("XREALSCREEN_HAND_MODELS") is { Length: > 0 } env && HandTracker.ModelsExist(env))
        {
            return env;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "artifacts", "models", "hands");
            if (HandTracker.ModelsExist(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
