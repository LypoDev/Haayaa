namespace Haayaa.Core.Permissions;

/// <summary>Description affichable d'une permission.</summary>
public sealed record PermissionInfo(string Id, string Title, string Description, string Glyph, bool Sensitive);

/// <summary>
/// Permissions qu'un widget peut demander dans son manifest. Sans permission, un widget n'a accès
/// ni au réseau, ni au système de fichiers, ni aux informations système.
/// </summary>
public static class WidgetPermissions
{
    /// <summary>CPU, RAM, disques, réseau, batterie (rafraîchissement 1 s).</summary>
    public const string SystemRead = "system.read";

    /// <summary>Requêtes vers Internet (fetch).</summary>
    public const string Network = "network";

    /// <summary>Stockage clé/valeur propre au widget.</summary>
    public const string Storage = "storage";

    /// <summary>Couleurs extraites du fond d'écran.</summary>
    public const string ThemeRead = "theme.read";

    /// <summary>Notifications Windows.</summary>
    public const string Notifications = "notifications";

    /// <summary>Lecture de la session multimédia en cours et contrôle de la lecture.</summary>
    public const string Media = "media";

    /// <summary>Lecture des événements des agendas ajoutés dans Haayaa (Réglages › Agendas).</summary>
    public const string CalendarsRead = "calendars.read";

    /// <summary>Lumières Philips Hue : état et commandes du pont Hue et de l'application Hue Sync.</summary>
    public const string Hue = "hue";

    private static readonly Dictionary<string, PermissionInfo> s_infos = new(StringComparer.Ordinal)
    {
        [SystemRead] = new(SystemRead, "Informations système",
            "Lire l'utilisation du processeur, de la mémoire, du GPU, des disques, du réseau et l'état de la batterie (actualisé chaque seconde).",
            "\uE950", false),
        [Network] = new(Network, "Accès à Internet",
            "Envoyer des requêtes vers Internet. Sans cette permission, le widget fonctionne entièrement hors ligne.",
            "\uE774", true),
        [Storage] = new(Storage, "Stockage local",
            "Enregistrer ses propres données (réglages, listes, notes), isolées de celles des autres widgets.",
            "\uE74E", false),
        [ThemeRead] = new(ThemeRead, "Couleurs du fond d'écran",
            "Lire la palette de couleurs extraite de votre fond d'écran pour s'y accorder.",
            "\uE790", false),
        [Notifications] = new(Notifications, "Notifications",
            "Afficher des notifications Windows (par exemple à la fin d'un minuteur).",
            "\uEA8F", false),
        [Media] = new(Media, "Contrôle multimédia",
            "Voir le titre en cours de lecture (toutes applications) et contrôler la lecture : lecture/pause, suivant, précédent.",
            "\uE8D6", true),
        [CalendarsRead] = new(CalendarsRead, "Vos agendas",
            "Lire les événements des agendas que vous avez ajoutés dans Haayaa (titre, horaires, lieu). Le widget ne voit pas leurs adresses.",
            "\uE787", true),
        [Hue] = new(Hue, "Lumières Philips Hue",
            "Voir l'état de vos lumières et les piloter : allumage, luminosité, scènes, et synchronisation avec l'application Hue Sync.",
            "\uEA80", true),
    };

    /// <summary>Toutes les permissions connues, dans l'ordre d'affichage.</summary>
    public static IReadOnlyList<string> All { get; } = new[] { SystemRead, Network, Storage, ThemeRead, Notifications, Media, CalendarsRead, Hue };

    public static bool IsKnown(string permission) => s_infos.ContainsKey(permission);

    /// <summary>Description d'une permission (une description générique si elle est inconnue).</summary>
    public static PermissionInfo Describe(string permission) =>
        s_infos.TryGetValue(permission, out var info)
            ? info
            : new PermissionInfo(permission, permission, "Permission inconnue (ignorée).", "\uE897", false);
}
