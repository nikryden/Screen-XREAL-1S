using System.Drawing;
using System.Runtime.CompilerServices;
using XrealScreen.Device.XrealOne;
using XrealScreen.Host.Hands;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Tests;

public class HandLatencyTests
{
    [Fact]
    public async Task LatestAsync_WhileTheReaderIsBusy_OnlyTheNewestFrameIsKept()
    {
        var firstTaken = new TaskCompletionSource();
        var restSent = new TaskCompletionSource();
        var skipped = new StrongBox<long>();
        var got = new List<ulong>();

        await foreach (var frame in HandCamera.LatestAsync(Source(firstTaken.Task, restSent), skipped, TestContext.Current.CancellationToken))
        {
            using (frame)
            {
                got.Add(frame.TimestampNs);
                if (got.Count == 1)
                {
                    firstTaken.SetResult();
                    await restSent.Task; // busy while frames 2, 3 and 4 arrive
                }
            }
        }

        Assert.Equal([1UL, 4UL], got);
        Assert.Equal(2, skipped.Value);
    }

    [Fact]
    public async Task LatestAsync_SourceFails_TheReaderGetsTheError()
    {
        var skipped = new StrongBox<long>();

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var frame in HandCamera.LatestAsync(Failing(), skipped, TestContext.Current.CancellationToken))
            {
                frame.Dispose();
            }
        });
    }

    [Fact]
    public void Fader_LostHand_FadesOut_ThenGoes()
    {
        var fader = new HandOutlineFader { FadeMilliseconds = 300 };
        var hand = Outline();

        Assert.Single(fader.Update([(1, hand)], 0));
        var fading = Assert.Single(fader.Update([], 150));
        Assert.Equal(HandOutlineFader.WeakOpacity * 0.5f, fading.Opacity, 3);
        Assert.Empty(fader.Update([], 300));
    }

    [Fact]
    public void Fader_HandFoundAgain_DropsTheFadingCopyAtOnce()
    {
        var fader = new HandOutlineFader();
        fader.Update([(1, Outline())], 0);

        var shown = fader.Update([(2, Outline())], 50); // new track id = the same hand found again

        Assert.Single(shown);
        Assert.Equal(1f, shown[0].Opacity);
    }

    [Fact]
    public void Fader_OtherHandStillTracked_KeepsBoth()
    {
        var fader = new HandOutlineFader();
        fader.Update([(1, Outline()), (2, Outline())], 0);

        var shown = fader.Update([(1, Outline())], 100);

        Assert.Equal(2, shown.Count);
        Assert.True(shown[1].Opacity < 1);
    }

    [Fact]
    public void Draw_HalfOpacity_HalvesTheEdge()
    {
        var full = Outline();
        using var a = HandOutlineRenderer.Draw(full, new Rectangle(0, 0, 1920, 1200), out var at)!;
        using var b = HandOutlineRenderer.Draw(full with { Opacity = 0.5f }, new Rectangle(0, 0, 1920, 1200), out _)!;

        // left edge of the index finger's first bone
        var knuckle = full.Joints[5];
        var middle = full.Joints[6];
        int x = (int)MathF.Round((knuckle.X + middle.X) / 2 - at.X - full.FingerRadius - 1.5f), y = (int)((knuckle.Y + middle.Y) / 2 - at.Y);
        Assert.InRange(b.GetPixel(x, y).A, a.GetPixel(x, y).A / 2 - 3, a.GetPixel(x, y).A / 2 + 3);
    }

    private static HandOutline Outline()
    {
        // an upright open hand around (500, 500): wrist 100 px below the middle knuckle, fingers 20 px apart
        var p = new PointF[21];
        p[0] = new(500, 600);
        p[1] = new(470, 570);
        p[2] = new(450, 540);
        p[3] = new(435, 515);
        p[4] = new(425, 495);
        float[] xs = [-25, 0, 22, 42];
        for (int f = 0; f < 4; f++)
        {
            int j = 5 + 4 * f;
            p[j] = new(500 + xs[f], 500);
            p[j + 1] = new(500 + xs[f], 460);
            p[j + 2] = new(500 + xs[f], 435);
            p[j + 3] = new(500 + xs[f], 415);
        }

        return new HandOutline(p, 10, HandSide.Right, HandGesture.Open, false, true);
    }

    private static EyeFrame Frame(ulong n) => new(n, 4, 2, 4, new byte[8]);

    private static async IAsyncEnumerable<EyeFrame> Source(Task firstTaken, TaskCompletionSource restSent)
    {
        yield return Frame(1);
        await firstTaken;
        yield return Frame(2);
        yield return Frame(3);
        yield return Frame(4);
        await Task.Delay(50); // let the pump hand frame 4 over before the reader goes on
        restSent.SetResult();
    }

    private static async IAsyncEnumerable<EyeFrame> Failing()
    {
        yield return Frame(1);
        await Task.Yield();
        throw new IOException("stream lost");
    }
}
