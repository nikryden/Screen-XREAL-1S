using XrealScreen.Core.Gaming;

namespace XrealScreen.Core.Tests;

public class BodyMoveControllerTests
{
    private sealed class Keys : IGameInputSink
    {
        public HashSet<string> Down { get; } = [];

        public bool Send(GameBinding binding, bool down)
        {
            if (down)
            {
                Down.Add(binding.ToString());
            }
            else
            {
                Down.Remove(binding.ToString());
            }

            return true;
        }
    }

    private static (BodyMoveController Body, Keys Keys) Create()
    {
        var keys = new Keys();
        return (new BodyMoveController(new GameInput(GameProfile.Skyrim, keys)), keys);
    }

    [Fact]
    public void ForwardRunsSecondSprintsBackStops()
    {
        var (body, keys) = Create();
        body.Apply(BodyMove.StepForward, 0);
        Assert.Equal(["W"], keys.Down);
        body.Apply(BodyMove.StepForward, 2000);
        Assert.Equal(["LeftAlt", "W"], keys.Down.Order(StringComparer.Ordinal));
        body.Apply(BodyMove.StepBack, 3000);
        Assert.Empty(keys.Down);
        Assert.Equal("standing", body.Describe());
    }

    [Fact]
    public void BackFromStandingWalksBackNextBackStops()
    {
        var (body, keys) = Create();
        body.Apply(BodyMove.StepBack, 0);
        Assert.Equal(["S"], keys.Down);
        body.Apply(BodyMove.StepBack, 1);
        Assert.Empty(keys.Down);
        body.Apply(BodyMove.StepBack, 2);
        body.Apply(BodyMove.StepForward, 3);
        Assert.Empty(keys.Down);
    }

    [Fact]
    public void SecondForwardSoonAfterIsTheSameStep()
    {
        var (body, keys) = Create();
        body.Apply(BodyMove.StepForward, 0);
        Assert.False(body.Apply(BodyMove.StepForward, 800));
        Assert.Equal(["W"], keys.Down);
    }

    [Fact]
    public void SideStepMovesOneStepAndTheReturnDoesNothing()
    {
        var (body, keys) = Create();
        body.Apply(BodyMove.StepForward, 0);
        body.Apply(BodyMove.StepLeft, 1000);
        Assert.Equal(["A", "W"], keys.Down.Order(StringComparer.Ordinal));
        Assert.Equal("run, strafe left", body.Describe());
        Assert.False(body.Update(1300));
        Assert.True(body.Update(1400));
        Assert.Equal(["W"], keys.Down);
        Assert.False(body.Apply(BodyMove.StepRight, 3000)); // back to the middle
        Assert.Equal(["W"], keys.Down);
        body.Apply(BodyMove.StepRight, 5000);
        Assert.Equal(["D", "W"], keys.Down.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SideOffsetIsForgottenAfterAPause()
    {
        var (body, keys) = Create();
        body.Apply(BodyMove.StepLeft, 0);
        body.Update(1000);
        body.Apply(BodyMove.StepRight, 10_000);
        Assert.Equal(["D"], keys.Down);
    }

    [Fact]
    public void CrouchAndStandUpToggleSneakOnce()
    {
        var keys = new Keys();
        var input = new GameInput(GameProfile.Skyrim, keys) { TapMilliseconds = 50 };
        var body = new BodyMoveController(input);
        Assert.True(body.Apply(BodyMove.Crouch, 0));
        Assert.Contains("LeftCtrl", keys.Down);
        input.Sync(60);
        Assert.False(body.Apply(BodyMove.Crouch, 100));
        Assert.Empty(keys.Down);
        Assert.True(body.Apply(BodyMove.StandUp, 200));
        Assert.False(body.Sneaking);
    }

    [Fact]
    public void RunningInPlaceStopsOnlyItsOwnRun()
    {
        var (body, keys) = Create();
        body.SetRunningInPlace(true, 0);
        Assert.Equal(["W"], keys.Down);
        body.SetRunningInPlace(false, 1);
        Assert.Empty(keys.Down);
        body.Apply(BodyMove.StepForward, 2);
        body.SetRunningInPlace(true, 3);
        body.SetRunningInPlace(false, 4);
        Assert.Equal(["W"], keys.Down);
        body.Stop();
        Assert.Empty(keys.Down);
    }
}
