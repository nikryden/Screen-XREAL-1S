using XrealScreen.Render.Presenter;

namespace XrealScreen.Render.Tests;

public class PresenterKeysTests
{
    [Theory]
    [InlineData(PresenterKeys.VkR, PresenterKey.Recenter)]
    [InlineData(PresenterKeys.VkQ, PresenterKey.Stop)]
    [InlineData(PresenterKeys.VkOemPlus, PresenterKey.Closer)]
    [InlineData(PresenterKeys.VkOemMinus, PresenterKey.Farther)]
    public void Match_CtrlLeftAlt_IsOurs(int vk, PresenterKey expected) =>
        Assert.Equal(expected, PresenterKeys.Match(vk, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false));

    [Fact]
    public void Match_AltGr_PassesThrough()
    {
        // AltGr = LCtrl + RAlt: Swedish AltGr+Plus types \, German AltGr+Q types @.
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkOemPlus, ctrl: true, leftAlt: false, rightAlt: true, shift: false, win: false));
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkQ, ctrl: true, leftAlt: false, rightAlt: true, shift: false, win: false));
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkOemPlus, ctrl: true, leftAlt: true, rightAlt: true, shift: false, win: false));
    }

    [Fact]
    public void Match_OtherKeysAndModifiers_PassThrough()
    {
        Assert.Null(PresenterKeys.Match(0x57 /* W */, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false));
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkR, ctrl: false, leftAlt: true, rightAlt: false, shift: false, win: false));
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkR, ctrl: true, leftAlt: true, rightAlt: false, shift: true, win: false));
        Assert.Null(PresenterKeys.Match(PresenterKeys.VkR, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: true));
    }

    [Fact]
    public void OncePerPress_OnlyRecenterAndStop()
    {
        Assert.True(PresenterKeys.IsOncePerPress(PresenterKey.Recenter));
        Assert.True(PresenterKeys.IsOncePerPress(PresenterKey.Stop));
        Assert.False(PresenterKeys.IsOncePerPress(PresenterKey.Closer));
        Assert.False(PresenterKeys.IsOncePerPress(PresenterKey.Farther));
    }
}
