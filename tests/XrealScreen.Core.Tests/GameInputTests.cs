using XrealScreen.Core.Gaming;

namespace XrealScreen.Core.Tests;

public class GameInputTests
{
    private sealed class Recorder : IGameInputSink
    {
        public List<string> Events { get; } = [];

        public bool Send(GameBinding binding, bool down)
        {
            Events.Add((down ? "+" : "-") + binding);
            return true;
        }
    }

    [Theory]
    [InlineData("W", 0x11)]
    [InlineData("a", 0x1E)]
    [InlineData("M", 0x32)]
    [InlineData("1", 0x02)]
    [InlineData("0", 0x0B)]
    [InlineData("Space", 0x39)]
    [InlineData("LeftAlt", 0x38)]
    [InlineData("F10", 0x44)]
    public void Binding_ParsesScanCodes(string name, int scan)
    {
        var binding = GameBinding.Parse(name);
        Assert.Equal(scan, binding.ScanCode);
        Assert.Equal(name.Length == 1 ? name.ToUpperInvariant() : name, binding.ToString());
    }

    [Fact]
    public void Binding_ParsesMouseAndRejectsUnknown()
    {
        Assert.Equal(GameMouseButton.Right, GameBinding.Parse("MouseRight").Button);
        Assert.False(GameBinding.TryParse("Hyper", out _));
        Assert.Empty(GameProfile.Skyrim.UnknownNames());
    }

    [Fact]
    public void Hold_PressesOnceAndReleases()
    {
        var sink = new Recorder();
        var input = new GameInput(GameProfile.Skyrim, sink);
        input.SetHeld(GameCommand.MoveForward, true, 0);
        input.SetHeld(GameCommand.MoveForward, true, 10);
        input.SetHeld(GameCommand.Sprint, true, 20);
        input.SetHeld(GameCommand.MoveForward, false, 30);
        Assert.Equal(["+W", "+LeftAlt", "-W"], sink.Events);
    }

    [Fact]
    public void Tap_ReleasesAfterItsTime()
    {
        var sink = new Recorder();
        var input = new GameInput(GameProfile.Skyrim, sink) { TapMilliseconds = 50 };
        input.Tap(GameCommand.Map, 100);
        input.Sync(140);
        Assert.Equal(["+M"], sink.Events);
        input.Sync(150);
        Assert.Equal(["+M", "-M"], sink.Events);
    }

    [Fact]
    public void FocusLoss_ReleasesAndFocusReturn_PressesHeldAgain()
    {
        var sink = new Recorder();
        bool focus = true;
        var input = new GameInput(GameProfile.Skyrim, sink, () => focus);
        input.SetHeld(GameCommand.StrafeLeft, true, 0);
        focus = false;
        input.Sync(10);
        input.Tap(GameCommand.Jump, 20); // dropped while away
        Assert.True(input.IsHeld(GameCommand.StrafeLeft));
        focus = true;
        input.Sync(30);
        Assert.Equal(["+A", "-A", "+A"], sink.Events);
    }

    [Fact]
    public void ReleaseAll_ReleasesEverything()
    {
        var sink = new Recorder();
        var input = new GameInput(GameProfile.Skyrim, sink);
        input.SetHeld(GameCommand.MoveForward, true, 0);
        input.SetHeld(GameCommand.LeftHand, true, 0);
        input.ReleaseAll();
        Assert.Empty(input.Held);
        Assert.Equal(["-MouseLeft", "-W"], sink.Events.Skip(2).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Favourites_CycleBothWays()
    {
        var input = new GameInput(GameProfile.Skyrim, new Recorder());
        Assert.Equal("1", input.CycleFavourite(1, 0));
        Assert.Equal("2", input.CycleFavourite(1, 100));
        Assert.Equal("1", input.CycleFavourite(-1, 200));
        Assert.Equal("8", input.CycleFavourite(-1, 300));
    }

    [Fact]
    public void Tap_DoesNotBreakAHeldKey()
    {
        var sink = new Recorder();
        var profile = GameProfile.Skyrim with
        {
            Bindings = new Dictionary<GameCommand, string> { [GameCommand.MoveForward] = "W", [GameCommand.Activate] = "W" },
        };
        var input = new GameInput(profile, sink);
        input.SetHeld(GameCommand.MoveForward, true, 0);
        input.Tap(GameCommand.Activate, 10);
        input.Sync(200);
        Assert.Equal(["+W"], sink.Events);
    }
}
