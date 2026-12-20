using Haayaa.Core.Input;
using Xunit;

namespace Haayaa.Core.Tests;

public class StartKeyTrackerTests
{
    private const int LWin = StartKeyTracker.VkLWin;
    private const int RWin = StartKeyTracker.VkRWin;
    private const int Esc = StartKeyTracker.VkEscape;
    private const int E = 0x45;
    private const int LCtrl = 0xA2;
    private const HotKeyModifiers None = HotKeyModifiers.None;
    private const HotKeyModifiers Ctrl = HotKeyModifiers.Control;

    [Fact]
    public void WinAlone_MasksOnPress_AndOpensOnRelease()
    {
        var t = new StartKeyTracker();

        var press = t.OnKey(LWin, down: true, wasDown: false, None);
        Assert.Equal(new StartKeyDecision(false, true, false), press);
        Assert.True(t.WinKeyDown);

        var release = t.OnKey(LWin, down: false, wasDown: true, None);
        Assert.Equal(new StartKeyDecision(false, false, true), release);
        Assert.False(t.WinKeyDown);
    }

    [Fact]
    public void AutoRepeat_SendsTheMaskOnce_AndStillOpens()
    {
        var t = new StartKeyTracker();
        t.OnKey(RWin, true, false, None);

        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, true, wasDown: true, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, true, wasDown: true, None));
        Assert.True(t.OnKey(RWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void WinShortcut_KeepsItsEffect_AndDoesNotOpen()
    {
        var t = new StartKeyTracker();
        Assert.True(t.OnKey(LWin, true, false, None).InjectMask);

        // Win+E : la lettre passe, sans action de notre part.
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(E, true, false, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(E, false, true, None));
        Assert.False(t.OnKey(LWin, false, true, None).OpenLauncher);

        // La touche Windows seule fonctionne de nouveau ensuite.
        t.OnKey(LWin, true, false, None);
        Assert.True(t.OnKey(LWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void ModifierHeldOrPressed_DoesNotOpen()
    {
        var t = new StartKeyTracker();

        // Ctrl tenu avant la touche Windows.
        Assert.True(t.OnKey(LWin, true, false, Ctrl).InjectMask);
        Assert.False(t.OnKey(LWin, false, true, Ctrl).OpenLauncher);

        // Ctrl pressé pendant (Win+Ctrl+flèche, par exemple).
        t.OnKey(LWin, true, false, None);
        t.OnKey(LCtrl, true, false, None);
        t.OnKey(LCtrl, false, true, Ctrl);
        Assert.False(t.OnKey(LWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void BothWinKeys_DoNotOpen()
    {
        var t = new StartKeyTracker();
        t.OnKey(LWin, true, false, None);
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, true, false, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, false, true, None));
        Assert.False(t.OnKey(LWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void MissedRelease_NextPressStartsOver()
    {
        var t = new StartKeyTracker();
        t.OnKey(LWin, true, false, None);
        t.OnKey(E, true, false, None); // Win+E, relâchement de Win jamais vu

        // Nouvel appui : la touche n'était plus enfoncée (wasDown faux).
        Assert.True(t.OnKey(LWin, true, wasDown: false, None).InjectMask);
        Assert.True(t.OnKey(LWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void UnrelatedRelease_IsIgnored()
    {
        var t = new StartKeyTracker();
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, false, true, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(E, true, false, None));
    }

    [Fact]
    public void CtrlEscape_IsSwallowed_AndOpensOnce()
    {
        var t = new StartKeyTracker();

        Assert.Equal(new StartKeyDecision(true, false, true), t.OnKey(Esc, true, false, Ctrl));

        // Répétition (Échap retenue : son état reste « relâché ») et relâchement : retenus, sans nouvelle ouverture.
        Assert.Equal(new StartKeyDecision(true, false, false), t.OnKey(Esc, true, false, Ctrl));
        Assert.Equal(new StartKeyDecision(true, false, false), t.OnKey(Esc, false, false, Ctrl));

        // Échap seule ensuite : normale.
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, true, false, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, false, true, None));
    }

    [Theory]
    [InlineData(HotKeyModifiers.Control | HotKeyModifiers.Shift)] // Gestionnaire des tâches
    [InlineData(HotKeyModifiers.Control | HotKeyModifiers.Alt)]
    [InlineData(HotKeyModifiers.Shift)]
    [InlineData(HotKeyModifiers.None)]
    public void OtherEscapeCombinations_PassThrough(HotKeyModifiers held)
    {
        var t = new StartKeyTracker();
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, true, false, held));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, false, true, held));
    }

    [Fact]
    public void CtrlEscape_WithMissedRelease_DoesNotEatTheNextEscape()
    {
        var t = new StartKeyTracker();
        Assert.True(t.OnKey(Esc, true, false, Ctrl).OpenLauncher);

        // Relâchement jamais vu, Ctrl relâché : l'Échap suivante passe normalement.
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, true, false, None));
    }

    [Fact]
    public void CtrlEscape_DuringWinKey_IsAShortcut()
    {
        var t = new StartKeyTracker();
        t.OnKey(LWin, true, false, None);
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(Esc, true, false, Ctrl));
        Assert.False(t.OnKey(LWin, false, true, Ctrl).OpenLauncher);
    }
}
