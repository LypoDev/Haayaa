using Haayaa.Core.Input;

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
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;

    public GeneralSettings General { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public EditSettings Edit { get; set; } = new();

    public DockSettings Dock { get; set; } = new();

    /// <summary>Agendas iCalendar affichés par le widget Calendrier (Réglages › Agendas).</summary>
    public CalendarSettings Calendars { get; set; } = new();

    /// <summary>Pont Philips Hue associé, pour le widget Philips Hue.</summary>
    public HueSettings Hue { get; set; } = new();

    /// <summary>Décisions de l'utilisateur : identifiant du widget → (permission → accordée ?).</summary>
    public Dictionary<string, Dictionary<string, bool>> Permissions { get; set; } = new(StringComparer.Ordinal);

    /// <summary>L'accueil du premier lancement a été vu (fenêtre fermée) : il ne s'affiche plus.</summary>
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
        Hue ??= new();
        Calendars ??= new();
        Calendars.Normalize();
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

        if (Version < 3)
        {
            // Version 3 : l'ancien raccourci par défaut du mode édition, Ctrl+Alt+E, empêchait de taper « € » (AltGr+E
            // sur un clavier français). Il est remplacé par le nouveau ; un raccourci choisi par l'utilisateur est gardé.
            Edit ??= new();
            if (HotKeyGesture.TryParse(Edit.HotKey, out var hotKey) &&
                HotKeyGesture.TryParse(EditSettings.LegacyDefaultHotKey, out var legacy) && hotKey == legacy)
            {
                Edit.HotKey = EditSettings.DefaultHotKey;
            }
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
    /// <summary>Raccourci par défaut, sans Ctrl+Alt : Windows le confond avec AltGr (AltGr+E donne « € »).</summary>
    public const string DefaultHotKey = "Win+Shift+E";

    /// <summary>Raccourci par défaut jusqu'à la version 2 des réglages (Haayaa 0.1.0).</summary>
    public const string LegacyDefaultHotKey = "Ctrl+Alt+E";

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

/// <summary>Pont Philips Hue associé à Haayaa (sans identifiant : aucun).</summary>
public sealed class HueSettings
{
    public string? BridgeId { get; set; }

    /// <summary>Adresse du pont sur le réseau local.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 443;

    /// <summary>Clé remise par le pont, chiffrée par Windows pour le compte de l'utilisateur.</summary>
    public string? Key { get; set; }

    /// <summary>Empreinte du certificat, pour un ancien pont qui n'est pas signé par Philips Hue.</summary>
    public string? Certificate { get; set; }
}

/// <summary>Agendas ajoutés par l'utilisateur.</summary>
public sealed class CalendarSettings
{
    /// <summary>Nombre maximal d'agendas.</summary>
    public const int MaxSources = 20;

    public List<CalendarSource> Sources { get; set; } = new();

    /// <summary>Écarte les agendas illisibles (identifiant invalide ou en double) et corrige noms et couleurs.</summary>
    public void Normalize()
    {
        Sources ??= new();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Sources = Sources
            .Where(s => s is not null && CalendarSource.IsValidId(s.Id) && seen.Add(s.Id))
            .Take(MaxSources)
            .ToList();
        foreach (var source in Sources)
        {
            source.Name = string.IsNullOrWhiteSpace(source.Name) ? "Agenda" : source.Name.Trim();
            if (source.Name.Length > CalendarSource.MaxNameLength)
            {
                source.Name = source.Name[..CalendarSource.MaxNameLength];
            }

            if (!CalendarSource.IsValidColor(source.Color))
            {
                source.Color = CalendarSource.DefaultColor;
            }

            if (string.IsNullOrWhiteSpace(source.Url))
            {
                source.Url = null;
            }
        }
    }
}

/// <summary>
/// Agenda iCalendar : abonnement (adresse .ics publiée par Google Agenda, Outlook…) ou fichier importé, copié dans
/// le dossier des agendas.
/// </summary>
public sealed class CalendarSource
{
    public const string DefaultColor = "#4F8CFF";

    public const int MaxNameLength = 80;

    /// <summary>Identifiant : 1 à 32 lettres minuscules ou chiffres (sert de nom au fichier de l'agenda).</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Adresse de l'abonnement (https ou http), null pour un fichier importé. Souvent secrète (« adresse secrète »
    /// de Google Agenda) : jamais transmise aux widgets ni écrite en entier dans le journal.
    /// </summary>
    public string? Url { get; set; }

    /// <summary>Couleur « #RRGGBB » des événements.</summary>
    public string Color { get; set; } = DefaultColor;

    /// <summary>Événements affichés (faux : agenda masqué, gardé dans la liste).</summary>
    public bool Visible { get; set; } = true;

    public static bool IsValidId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 32 && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    public static bool IsValidColor(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);
}
