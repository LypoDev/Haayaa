namespace Haayaa.Core.Input;

/// <summary>Suite à donner à un événement clavier vu par le crochet bas niveau.</summary>
/// <param name="Swallow">L'événement est retenu (ni Windows ni les applications ne le reçoivent).</param>
/// <param name="InjectMask">
/// Envoyer aussitôt une touche neutre (appui et relâchement) : la touche Windows n'est alors plus « seule » aux yeux de
/// Windows, qui n'ouvrira pas son menu Démarrer à son relâchement. Les raccourcis Win+lettre restent intacts.
/// </param>
/// <param name="OpenLauncher">Ouvrir (ou fermer) le lanceur, comme un clic sur le bouton Démarrer du dock.</param>
public readonly record struct StartKeyDecision(bool Swallow, bool InjectMask, bool OpenLauncher)
{
    /// <summary>Événement transmis tel quel, sans action.</summary>
    public static StartKeyDecision Pass => default;
}

/// <summary>
/// Touche Windows pressée seule (et Ctrl+Échap) : ouvre le lanceur de Haayaa à la place du menu Démarrer de Windows.
/// <list type="bullet">
/// <item>Touche Windows : son appui est transmis normalement, suivi d'une touche neutre (<see cref="StartKeyDecision.InjectMask"/>)
/// pour que Windows n'ouvre pas son menu. Si aucune autre touche n'a été pressée avant son relâchement (ni Ctrl, Maj
/// ou Alt tenus), le lanceur s'ouvre. Win+E, Win+D, Win+Maj+S… gardent leur effet habituel.</item>
/// <item>Ctrl+Échap (raccourci du menu Démarrer) : retenu et remplacé par l'ouverture du lanceur. Ctrl+Maj+Échap
/// (Gestionnaire des tâches) n'est pas concerné.</item>
/// </list>
/// Logique pure (sans Win32) : le crochet fournit pour chaque événement l'état précédent de la touche et les
/// modificateurs tenus.
/// </summary>
public sealed class StartKeyTracker
{
    public const int VkLWin = 0x5B;
    public const int VkRWin = 0x5C;
    public const int VkEscape = 0x1B;

    /// <summary>Touche neutre envoyée pour masquer la touche Windows (code non attribué, comme le fait AutoHotkey).</summary>
    public const int VkMask = 0xE8;

    private int _winKey;   // touche Windows actuellement enfoncée (0 = aucune)
    private bool _alone;   // aucune autre touche depuis son appui
    private bool _escapeHeld; // Ctrl+Échap retenu : la répétition et le relâchement d'Échap le sont aussi

    /// <summary>Vrai entre l'appui et le relâchement d'une touche Windows.</summary>
    public bool WinKeyDown => _winKey != 0;

    /// <param name="virtualKey">Code de touche virtuelle de l'événement.</param>
    /// <param name="down">Appui (sinon relâchement).</param>
    /// <param name="wasDown">La touche était déjà enfoncée avant cet événement (répétition automatique).</param>
    /// <param name="held">Ctrl, Maj et Alt tenus au moment de l'événement (la touche Windows est suivie ici).</param>
    public StartKeyDecision OnKey(int virtualKey, bool down, bool wasDown, HotKeyModifiers held)
    {
        held &= HotKeyModifiers.Control | HotKeyModifiers.Shift | HotKeyModifiers.Alt;
        if (virtualKey is VkLWin or VkRWin)
        {
            return down ? OnWinDown(virtualKey, wasDown, held) : OnWinUp(virtualKey);
        }

        if (virtualKey == VkEscape)
        {
            if (down)
            {
                if (_escapeHeld)
                {
                    if (held == HotKeyModifiers.Control)
                    {
                        return new StartKeyDecision(Swallow: true, InjectMask: false, OpenLauncher: false); // répétition
                    }

                    _escapeHeld = false; // relâchement manqué : Échap redevient normale
                }

                if (_winKey == 0 && held == HotKeyModifiers.Control && !wasDown)
                {
                    _escapeHeld = true;
                    return new StartKeyDecision(Swallow: true, InjectMask: false, OpenLauncher: true);
                }
            }
            else if (_escapeHeld)
            {
                _escapeHeld = false;
                return new StartKeyDecision(Swallow: true, InjectMask: false, OpenLauncher: false);
            }
        }

        if (down && _winKey != 0)
        {
            _alone = false; // Win+autre touche : raccourci de Windows ou d'une application
        }

        return StartKeyDecision.Pass;
    }

    private StartKeyDecision OnWinDown(int virtualKey, bool wasDown, HotKeyModifiers held)
    {
        if (_winKey != 0 && virtualKey != _winKey)
        {
            _alone = false; // les deux touches Windows ensemble
            return StartKeyDecision.Pass;
        }

        if (_winKey == virtualKey && wasDown)
        {
            return StartKeyDecision.Pass; // répétition automatique : touche neutre déjà envoyée
        }

        // Nouvel appui (ou relâchement précédent manqué : la touche n'était plus enfoncée).
        _winKey = virtualKey;
        _alone = held == HotKeyModifiers.None;
        return new StartKeyDecision(Swallow: false, InjectMask: true, OpenLauncher: false);
    }

    private StartKeyDecision OnWinUp(int virtualKey)
    {
        if (virtualKey != _winKey)
        {
            return StartKeyDecision.Pass;
        }

        var open = _alone;
        _winKey = 0;
        _alone = false;
        return new StartKeyDecision(Swallow: false, InjectMask: false, OpenLauncher: open);
    }

    /// <summary>Oublie l'état en cours (crochet réinstallé, session verrouillée…).</summary>
    public void Reset()
    {
        _winKey = 0;
        _alone = false;
        _escapeHeld = false;
    }
}
