using XrealScreen.Core.Gaming;
using XrealScreen.Core.Recording;
using XrealScreen.Core.Tracking;

namespace XrealScreen.Core.Tests;

/// <summary>
/// M10 G2: the body-move detector on clips of the G0 standing recording (XREAL 1S, software 2.1.0,
/// 2026-12-05; docs/findings/body-moves-imu.md). Cut with <c>xrs imu moves --cut</c>.
/// </summary>
public class BodyMoveDetectorTests
{
    // Each clip starts about 2 s before its first spoken move, inside the detector's warm-up, so that move is not
    // reported; the full recording finds it (xrs imu moves: 71/80 steps, 10/10 crouch / stand up, 0 in free look).
    [Theory]
    [InlineData("1s-g0-steps-forward-back-sw2.1.0.xrimu", "StepBack StepForward StepBack StepForward StepBack")]
    [InlineData("1s-g0-steps-left-right-sw2.1.0.xrimu", "StepRight StepLeft StepRight StepLeft")]
    [InlineData("1s-g0-crouch-sw2.1.0.xrimu", "Crouch StandUp")]
    [InlineData("1s-g0-free-look-sw2.1.0.xrimu", "")]
    public async Task Recording_GivesTheSpokenMoves(string fixture, string expected)
    {
        var (moves, _) = await ReplayAsync(fixture);
        Assert.Equal(expected, string.Join(' ', moves));
    }

    [Fact]
    public async Task RunningInPlace_IsOnWhileRunningAndOffAfter()
    {
        var (moves, walking) = await ReplayAsync("1s-g0-run-in-place-sw2.1.0.xrimu");
        Assert.Empty(moves);
        Assert.True(walking.Take(walking.Count / 2).Count(w => w) > walking.Count / 4, "on for most of the running half");
        Assert.False(walking[^1], "off once standing still");
    }

    private static async Task<(List<string> Moves, List<bool> Walking)> ReplayAsync(string fixture)
    {
        var ct = TestContext.Current.CancellationToken;
        var tracker = new HeadTracker();
        var detector = new BodyMoveDetector();
        var moves = new List<string>();
        var walking = new List<bool>();
        long n = 0;
        await foreach (var sample in XrimuFile.ReadAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", fixture), ct))
        {
            if (detector.Update(sample, tracker.Update(sample)) is { } e)
            {
                moves.Add(e.Move.ToString());
            }

            if (n++ % 100 == 0)
            {
                walking.Add(detector.WalkingInPlace);
            }
        }

        return (moves, walking);
    }
}
