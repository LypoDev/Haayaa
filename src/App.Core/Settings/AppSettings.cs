namespace Haayaa.Core.Settings;

/// <summary>Couche du bureau où sont affichés les widgets.</summary>
public enum WidgetLayer
{
    /// <summary>Entre le fond d'écran et les icônes (par défaut).</summary>
    BehindIcons,

    /// <summary>Au-dessus des icônes (toujours derrière les fenêtres).</summary>
    AboveIcons,
}

public enum ThemeMode
{
    /// <summary>Suit le mode clair/sombre des applications Windows.</summary>
    System,
    Dark,
    Light,
}

public enum DockPosition
{
    /// <summary>Dock flottant centré en bas de l'écran.</summary>
    Bottom,

    /// <summary>Barre latérale à gauche (réserve l'espace à l'écran).</summary>
    Left,

    /// <summary>Barre latérale à droite (réserve l'espace à l'écran).</summary>
    Right,
}

/// <summary>Réglages de l'application (%APPDATA%\Haayaa\settings.json).</summary>
public sealed class AppSettings
{
    /// <summary>Version actuelle du format (voir <see cref="Migrate"/>).</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public GeneralSettings General { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public EditSettings Edit { get; set; } = new();

    public DockSettings Dock { get; set; } = new();

    /// <summary>Décisions de l'utilisateur : identifiant du widget → (permission → accordée ?).</summary>
    public Dictionary<string, Dictionary<string, bool>> Permissions { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Le premier lancement (widgets par défaut) a déjà eu lieu.</summary>
    public bool FirstRunCompleted { get; set; }

    /// <summary>Corrige les valeurs hors limites (fichier modifié à la main, ancienne version…).</summary>
    public void Normalize()
    {
        General ??= new();
        Appearance ??= new();
        Edit ??= new();
        Dock ??= new();
        Permissions ??= new(StringComparer.Ordinal);
        Appearance.CardOpacity = Math.Clamp(Appearance.CardOpacity, 0.15, 1.0);
        Appearance.CornerRadius = Math.Clamp(Appearance.CornerRadius, 0, 40);
        Edit.GridSize = Math.Clamp(Edit.GridSize, 4, 128);
        if (string.IsNullOrWhiteSpace(Edit.HotKey))
        {
            Edit.HotKey = EditSettings.DefaultHotKey;
        }

        Dock.IconSize = Math.Clamp(Dock.IconSize, 24, 96);
    }

    /// <summary>
    /// Met à niveau des réglages enregistrés par une version précédente. Renvoie vrai si quelque chose a changé
    /// (le fichier doit alors être réécrit).
    /// </summary>
    public bool Migrate()
    {
        if (Version >= CurrentVersion)
        {
            return false;
        }

        if (Version < 2)
        {
            // Version 2 : Haayaa remplace l'interface du bureau dès l'installation (dock à la place de la barre
            // des tâches). Ces deux options étaient désactivées par défaut : on les active une fois.
            Dock ??= new();
            Dock.Enabled = true;
            Dock.ReplaceTaskbar = true;
        }

        Version = CurrentVersion;
        return true;
    }
}

public sealed class GeneralSettings
{
    /// <summary>Lancer l'application à l'ouverture de session.</summary>
    public bool StartWithWindows { get; set; }

    public WidgetLayer Layer { get; set; } = WidgetLayer.BehindIcons;

    /// <summary>Mode développeur : outils de développement (F12) dans les widgets.</summary>
    public bool DeveloperMode { get; set; }

    /// <summary>Économie de mémoire : les widgets réduisent leurs caches WebView2 (ils restent affichés et actifs).</summary>
    public bool WidgetMemorySaver { get; set; } = true;

    /// <summary>Version installée : rechercher et télécharger les nouvelles versions (publications GitHub du projet).</summary>
    public bool CheckForUpdates { get; set; } = true;
}

public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>Couleur d'accent imposée (#RRGGBB) ; null = accent de Windows (ou du fond d'écran).</summary>
    public string? AccentColor { get; set; }

    /// <summary>Teinter les widgets avec les couleurs extraites du fond d'écran.</summary>
    public bool UseWallpaperColors { get; set; }

    /// <summary>Opacité du fond des cartes (0,15 à 1).</summary>
    public double CardOpacity { get; set; } = 0.62;

    /// <summary>Flou léger (« verre dépoli ») derrière les cartes.</summary>
    public bool Blur { get; set; } = true;

    /// <summary>Ombre douce sous les cartes (elle suit leurs coins arrondis).</summary>
    public bool Shadow { get; set; } = true;

    /// <summary>Rayon des coins arrondis (DIP).</summary>
    public double CornerRadius { get; set; } = 18;
}

public sealed class EditSettings
{
    public const string DefaultHotKey = "Ctrl+Alt+E";

    /// <summary>Raccourci global du mode édition.</summary>
    public string HotKey { get; set; } = DefaultHotKey;

    /// <summary>Grille magnétique pendant le déplacement et le redimensionnement.</summary>
    public bool SnapToGrid { get; set; } = true;

    /// <summary>Pas de la grille (DIP).</summary>
    public int GridSize { get; set; } = 16;

    /// <summary>Afficher la grille en mode édition.</summary>
    public bool ShowGrid { get; set; } = true;
}

public sealed class DockSettings
{
    /// <summary>Dock activé.</summary>
    public bool Enabled { get; set; } = true;

    public DockPosition Position { get; set; } = DockPosition.Bottom;

    /// <summary>Masquage automatique (réapparaît au bord de l'écran).</summary>
    public bool AutoHide { get; set; }

    /// <summary>Masquage automatique tant qu'une fenêtre agrandie est au premier plan (elle occupe alors tout l'écran).</summary>
    public bool HideOnMaximized { get; set; } = true;

    /// <summary>Masquer la barre des tâches de Windows tant que le dock est actif.</summary>
    public bool ReplaceTaskbar { get; set; } = true;

    /// <summary>Le bouton Démarrer ouvre le lanceur de Haayaa (sinon le menu Démarrer de Windows).</summary>
    public bool UseLauncher { get; set; } = true;

    /// <summary>La touche Windows (seule) et Ctrl+Échap ouvrent aussi le lanceur, à la place du menu Démarrer de Windows.</summary>
    public bool WinKeyOpensLauncher { get; set; } = true;

    /// <summary>Indicateurs système dans le dock : réseau, son, batterie.</summary>
    public bool ShowSystemIcons { get; set; } = true;

    /// <summary>Icônes des applications en arrière-plan (zone de notification) dans le dock.</summary>
    public bool ShowTrayIcons { get; set; } = true;

    /// <summary>Taille des icônes (DIP).</summary>
    public int IconSize { get; set; } = 44;

    /// <summary>Effet de loupe au survol (dock flottant en bas).</summary>
    public bool Magnify { get; set; } = true;

    public bool ShowClock { get; set; } = true;

    public bool ShowRunningApps { get; set; } = true;

    /// <summary>Applications épinglées (null au premier lancement : importées depuis la barre des tâches).</summary>
    public List<DockPin>? Pins { get; set; }
}

/// <summary>Application épinglée dans le dock.</summary>
public sealed class DockPin
{
    /// <summary>Chemin du raccourci (.lnk) ou de l'exécutable, ou identifiant d'application (AUMID) préfixé de « shell:AppsFolder\ ».</summary>
    public string Path { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string? Arguments { get; set; }
}
