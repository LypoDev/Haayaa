using Haayaa.Core.Input;

namespace Haayaa.Core.Tests;

public class HotKeyGestureTests
{
    [Fact]
    public void DefaultShortcut_Parses()
    {
        Assert.True(HotKeyGesture.TryParse("Ctrl+Alt+E", out var g));
        Assert.Equal(HotKeyModifiers.Control | HotKeyModifiers.Alt, g.Modifiers);
        Assert.Equal('E', g.VirtualKey);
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
    [InlineData("Alt+Space")]
    public void ToString_RoundTrips(string text)
    {
        Assert.True(HotKeyGesture.TryParse(text, out var g));
        Assert.True(HotKeyGesture.TryParse(g.ToString(), out var again));
        Assert.Equal(g, again);
    }
}
