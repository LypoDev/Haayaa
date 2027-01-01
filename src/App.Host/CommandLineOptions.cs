namespace Haayaa.Host;

/// <summary>Options de ligne de commande.</summary>
public sealed class CommandLineOptions
{
    /// <summary>Affiche une horloge de test sur chaque écran (vérification de la phase 1), sans charger la disposition.</summary>
    public bool TestClock { get; private set; }

    /// <summary>Exécute l'autotest des permissions puis quitte (code de sortie 0 si tout est conforme).</summary>
    public bool SelfTest { get; private set; }

    /// <summary>Écrit l'arbre des fenêtres du bureau dans le journal puis quitte.</summary>
    public bool DumpDesktop { get; private set; }

    /// <summary>Capture le bureau (même masqué) dans un fichier PNG après le démarrage, puis continue.</summary>
    public string? CaptureDesktopPath { get; private set; }

    /// <summary>Tests des widgets : enregistre le rendu de chaque widget (son contenu seul) dans ce dossier.</summary>
    public string? CaptureWidgetsDir { get; private set; }

    /// <summary>Délai avant la capture (secondes).</summary>
    public int CaptureDelaySeconds { get; private set; } = 6;

    /// <summary>Quitte automatiquement après N secondes (tests).</summary>
    public int? ExitAfterSeconds { get; private set; }

    /// <summary>Dossier de données alternatif (isole réglages, disposition et cache).</summary>
    public string? DataDir { get; private set; }

    /// <summary>Autre galerie de widgets : adresse HTTPS, ou dossier préparé par build/gallery.ps1 (essai avant publication).</summary>
    public string? GalleryAddress { get; private set; }

    /// <summary>Démarre directement en mode édition.</summary>
    public bool StartInEditMode { get; private set; }

    /// <summary>Ouvre la fenêtre de réglages au démarrage.</summary>
    public bool OpenSettings { get; private set; }

    /// <summary>Avec --capture-desktop : capture aussi l'écran réel (fenêtres ouvertes comprises).</summary>
    public bool CaptureScreen { get; private set; }

    /// <summary>Rend les fenêtres de l'application en PNG dans ce dossier, puis quitte (vérification visuelle).</summary>
    public string? RenderUiDir { get; private set; }

    /// <summary>Simule un redémarrage de l'Explorateur (réaccrochage complet) après N secondes.</summary>
    public int? SimulateReattachSeconds { get; private set; }

    /// <summary>Tests fonctionnels des widgets intégrés (scénarios exécutés dans chaque WebView2).</summary>
    public bool WidgetTests { get; private set; }

    /// <summary>Rétablit la barre des tâches de Windows (si le dock l'avait masquée) puis quitte.</summary>
    public bool RestoreTaskbar { get; private set; }

    /// <summary>Enregistre une image du dock après le délai de capture (diagnostic).</summary>
    public string? CaptureDockPath { get; private set; }

    /// <summary>Ouvre le lanceur (comme le bouton Démarrer du dock) après ce délai, note son état puis le ferme (diagnostic).</summary>
    public int? OpenLauncherSeconds { get; private set; }

    /// <summary>Remplace le dossier de données (utilisé par l'autotest pour s'isoler des données réelles).</summary>
    public void UseDataDir(string dir) => DataDir = dir;

    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        var o = new CommandLineOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i].Trim();
            string? Next() => i + 1 < args.Count ? args[++i] : null;

            switch (a.ToLowerInvariant())
            {
                case "--test-clock":
                    o.TestClock = true;
                    break;
                case "--selftest":
                    o.SelfTest = true;
                    break;
                case "--dump-desktop":
                    o.DumpDesktop = true;
                    break;
                case "--capture-desktop":
                    o.CaptureDesktopPath = Next();
                    break;
                case "--capture-widgets":
                    o.CaptureWidgetsDir = Next();
                    break;
                case "--capture-delay":
                    if (int.TryParse(Next(), out var d))
                    {
                        o.CaptureDelaySeconds = Math.Clamp(d, 1, 120);
                    }

                    break;
                case "--exit-after":
                    if (int.TryParse(Next(), out var s))
                    {
                        o.ExitAfterSeconds = Math.Clamp(s, 1, 3600);
                    }

                    break;
                case "--data-dir":
                    o.DataDir = Next();
                    break;
                case "--gallery":
                    o.GalleryAddress = Next();
                    break;
                case "--edit":
                    o.StartInEditMode = true;
                    break;
                case "--settings":
                    o.OpenSettings = true;
                    break;
                case "--capture-screen":
                    o.CaptureScreen = true;
                    break;
                case "--render-ui":
                    o.RenderUiDir = Next();
                    break;
                case "--widget-tests":
                    o.WidgetTests = true;
                    break;
                case "--restore-taskbar":
                    o.RestoreTaskbar = true;
                    break;
                case "--capture-dock":
                    o.CaptureDockPath = Next();
                    break;
                case "--open-launcher":
                    if (int.TryParse(Next(), out var l))
                    {
                        o.OpenLauncherSeconds = Math.Clamp(l, 1, 3600);
                    }

                    break;
                case "--simulate-reattach":
                    if (int.TryParse(Next(), out var r))
                    {
                        o.SimulateReattachSeconds = Math.Clamp(r, 1, 3600);
                    }

                    break;
            }
        }

        return o;
    }
}
