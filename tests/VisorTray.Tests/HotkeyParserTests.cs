using VisorTray.Core.Input;
using Xunit;

namespace VisorTray.Tests;

public sealed class HotkeyParserTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x20u, "Ctrl+Alt+Space")]
    [InlineData("ctrl + alt + v", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, (uint)'V', "Ctrl+Alt+V")]
    [InlineData("Ctrl+Alt+K", HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, (uint)'K', "Ctrl+Alt+K")]
    [InlineData("Alt+Shift+F12", HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat, 0x7Bu, "Alt+Shift+F12")]
    [InlineData("Win+Spacebar", HotkeyModifiers.Win | HotkeyModifiers.NoRepeat, 0x20u, "Win+Space")]
    public void TryParse_ValidShortcuts_ReturnExpectedChord(
        string input,
        HotkeyModifiers expectedMods,
        uint expectedVk,
        string expectedCanonical)
    {
        bool parsed = HotkeyParser.TryParse(input, out HotkeyChord chord);

        Assert.True(parsed);
        Assert.Equal(expectedMods, chord.Modifiers);
        Assert.Equal(expectedVk, chord.VirtualKeyCode);
        Assert.Equal(expectedCanonical, chord.CanonicalText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Space")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+UnknownKey")]
    public void TryParse_InvalidShortcuts_ReturnsFalse(string input)
    {
        bool parsed = HotkeyParser.TryParse(input, out _);
        Assert.False(parsed);
    }
}
