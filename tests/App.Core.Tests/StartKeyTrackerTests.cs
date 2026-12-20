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
    public void WinAlone_PressPasses_ReleaseIsReplayedBehindTheMask_AndOpens()
    {
        var t = new StartKeyTracker();

        // L'appui va à Windows tel quel : aucune touche neutre à ce moment (elle passerait avant lui).
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, down: true, wasDown: false, None));
        Assert.True(t.WinKeyDown);

        // Le relâchement est retenu et rejoué derrière la touche neutre ; le lanceur s'ouvre.
        var release = t.OnKey(LWin, down: false, wasDown: true, None);
        Assert.Equal(new StartKeyDecision(Swallow: true, ReplayMaskedRelease: true, OpenLauncher: true), release);
        Assert.False(t.WinKeyDown);
    }

    [Fact]
    public void AutoRepeat_PassesThrough_AndTheReleaseIsStillMasked()
    {
        var t = new StartKeyTracker();
        t.OnKey(RWin, true, false, None);

        // Touche tenue longtemps : chaque répétition passe, le masque reste placé juste avant le relâchement.
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, true, wasDown: true, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(RWin, true, wasDown: true, None));
        var release = t.OnKey(RWin, false, true, None);
        Assert.True(release is { Swallow: true, ReplayMaskedRelease: true, OpenLauncher: true });
    }

    [Fact]
    public void WinShortcut_KeepsItsEffect_AndDoesNotOpen()
    {
        var t = new StartKeyTracker();
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, true, false, None));

        // Win+E : la lettre passe, sans action de notre part, et le relâchement de Win aussi (aucun masque).
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(E, true, false, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(E, false, true, None));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, false, true, None));

        // La touche Windows seule fonctionne de nouveau ensuite.
        t.OnKey(LWin, true, false, None);
        Assert.True(t.OnKey(LWin, false, true, None).OpenLauncher);
    }

    [Fact]
    public void ModifierHeldOrPressed_DoesNotOpen()
    {
        var t = new StartKeyTracker();

        // Ctrl tenu avant la touche Windows : tout passe, Windows gère la combinaison.
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, true, false, Ctrl));
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, false, true, Ctrl));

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
        Assert.Equal(StartKeyDecision.Pass, t.OnKey(LWin, true, wasDown: false, None));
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
    public void ReleaseIsOnlyReplayed_WhenItIsAlsoSwallowed()
    {
        // Rejouer un relâchement que Windows recevrait aussi le doublerait : les deux vont toujours ensemble.
        var t = new StartKeyTracker();
        var keys = new (int Vk, bool Down, bool WasDown, HotKeyModifiers Held)[]
        {
            (LWin, true, false, None), (LWin, false, true, None),
            (LWin, true, false, None), (E, true, false, None), (E, false, true, None), (LWin, false, true, None),
            (LWin, true, false, Ctrl), (LWin, false, true, Ctrl),
            (Esc, true, false, Ctrl), (Esc, false, true, Ctrl),
        };

        foreach (var (vk, down, wasDown, held) in keys)
        {
            var d = t.OnKey(vk, down, wasDown, held);
            Assert.True(!d.ReplayMaskedRelease || d.Swallow);
        }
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
