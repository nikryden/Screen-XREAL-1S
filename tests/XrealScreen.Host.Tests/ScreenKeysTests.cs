namespace XrealScreen.Host.Tests;

public class ScreenKeysTests
{
    private const int Key0 = ScreenKeys.VirtualKey0;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    public void CtrlLeftAlt_DigitUpToScreenCount_IsOurs(int digit, int expected) =>
        Assert.Equal(expected, ScreenKeys.Match(Key0 + digit, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false, screenCount: 3));

    [Fact]
    public void DigitAboveScreenCount_PassesThrough() =>
        Assert.Null(ScreenKeys.Match(Key0 + 4, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false, screenCount: 3));

    [Fact]
    public void SevenIsNeverOurs_EvenWithMoreScreens() =>
        Assert.Null(ScreenKeys.Match(Key0 + 7, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false, screenCount: 9));

    [Theory]
    [InlineData(2)] // AltGr+2 = @ in Swedish
    [InlineData(4)] // AltGr+4 = $
    [InlineData(0)] // AltGr+0 = }
    public void AltGr_PassesThrough(int digit) =>
        Assert.Null(ScreenKeys.Match(Key0 + digit, ctrl: true, leftAlt: false, rightAlt: true, shift: false, win: false, screenCount: 6));

    [Theory]
    [InlineData(false, true, false, false)] // Alt only
    [InlineData(true, false, false, false)] // Ctrl only
    [InlineData(true, true, true, false)]   // + Shift
    [InlineData(true, true, false, true)]   // + Win
    public void OtherModifiers_PassThrough(bool ctrl, bool leftAlt, bool shift, bool win) =>
        Assert.Null(ScreenKeys.Match(Key0 + 1, ctrl, leftAlt, rightAlt: false, shift, win, screenCount: 6));

    [Fact]
    public void LetterKey_PassesThrough() =>
        Assert.Null(ScreenKeys.Match(0x57 /* W */, ctrl: true, leftAlt: true, rightAlt: false, shift: false, win: false, screenCount: 6));
}
