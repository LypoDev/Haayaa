using Haayaa.Core.Input;

namespace Haayaa.Core.Tests;

public class HotKeyGestureTests
{
    [Fact]
    public void DefaultShortcut_Parses_AndLeavesAltGrFree()
    {
        Assert.True(HotKeyGesture.TryParse(Settings.EditSettings.DefaultHotKey, out var g));
        Assert.Equal(HotKeyModifiers.Win | HotKeyModifiers.Shift, g.Modifiers);
        Assert.Equal('E', g.VirtualKey);
        Assert.False(g.UsesAltGr);
        Assert.Equal("Win+Shift+E", g.ToString());
        Assert.Equal("Win+Maj+E", g.ToDisplayString());
    }

    [Fact]
    public void LegacyShortcut_UsesAltGr()
    {
        // Ctrl+Alt+E (défaut de la version 0.1.0) équivaut à AltGr+E, qui tape « € » sur un clavier français.
        Assert.True(HotKeyGesture.TryParse(Settings.EditSettings.LegacyDefaultHotKey, out var g));
        Assert.Equal(HotKeyModifiers.Control | HotKeyModifiers.Alt, g.Modifiers);
        Assert.True(g.UsesAltGr);
        Assert.True(new HotKeyGesture(HotKeyModifiers.Control | HotKeyModifiers.Alt | HotKeyModifiers.Shift, 'E').UsesAltGr);
        Assert.False(new HotKeyGesture(HotKeyModifiers.Win | HotKeyModifiers.Control | HotKeyModifiers.Alt, 'E').UsesAltGr);
        Assert.False(new HotKeyGesture(HotKeyModifiers.Alt, 'E').UsesAltGr);
    }

    [Fact]
    public void ToString_PutsWinFirst()
    {
        var g = new HotKeyGesture(HotKeyModifiers.Shift | HotKeyModifiers.Control | HotKeyModifiers.Win, 0x74);
        Assert.Equal("Win+Ctrl+Shift+F5", g.ToString());
        Assert.Equal("Win+Ctrl+Maj+F5", g.ToDisplayString());
    }

    [Theory]
    [InlineData("ctrl+alt+e")]
    [InlineData(" Ctrl + Alt + E ")]
    [InlineData("Control+Alt+E")]
    public void Parsing_IsTolerant(string text)
    {
        Assert.True(HotKeyGesture.TryParse(text, out var g));
        Assert.Equal(new HotKeyGesture(HotKeyModifiers.Control | HotKeyModifiers.Alt, 'E'), g);
    }

    [Theory]
    [InlineData("Win+Shift+F2", 0x71)]
    [InlineData("Maj+Ctrl+F12", 0x7B)]
    [InlineData("Ctrl+Alt+Space", 0x20)]
    [InlineData("Ctrl+Alt+7", '7')]
    [InlineData("Alt+Suppr", 0x2E)]
    public void FrenchAndNamedKeys_Parse(string text, int vk)
    {
        Assert.True(HotKeyGesture.TryParse(text, out var g));
        Assert.Equal(vk, g.VirtualKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("E")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Shift+E")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Hyper+E")]
    [InlineData("Ctrl+F25")]
    public void InvalidShortcuts_AreRejected(string? text)
    {
        Assert.False(HotKeyGesture.TryParse(text, out _));
    }

    [Theory]
    [InlineData("Ctrl+Alt+E")]
    [InlineData("Ctrl+Shift+Win+F5")]
    [InlineData("Win+Shift+E")]
    [InlineData("Alt+Space")]
    public void ToString_RoundTrips(string text)
    {
        Assert.True(HotKeyGesture.TryParse(text, out var g));
        Assert.True(HotKeyGesture.TryParse(g.ToString(), out var again));
        Assert.Equal(g, again);
        Assert.True(HotKeyGesture.TryParse(g.ToDisplayString(), out var shown));
        Assert.Equal(g, shown);
    }
}
