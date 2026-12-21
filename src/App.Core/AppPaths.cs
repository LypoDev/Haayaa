namespace Haayaa.Core;

/// <summary>
/// Emplacements des fichiers de l'application.
/// <list type="bullet">
/// <item>%APPDATA%\Haayaa : réglages, disposition, stockage des widgets, widgets installés (itinérant).</item>
/// <item>%LOCALAPPDATA%\Haayaa : journaux, données WebView2, cache (local à la machine).</item>
/// </list>
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string roamingDir, string localDir, string installDir)
    {
        RoamingDir = roamingDir;
        LocalDir = localDir;
        InstallDir = installDir;
    }

    /// <summary>Dossier itinérant (%APPDATA%\Haayaa).</summary>
    public string RoamingDir { get; }

    /// <summary>Dossier local (%LOCALAPPDATA%\Haayaa).</summary>
    public string LocalDir { get; }

    /// <summary>Dossier d'installation (à côté de l'exécutable).</summary>
    public string InstallDir { get; }

    public string SettingsFile => Path.Combine(RoamingDir, "settings.json");

    public string LayoutFile => Path.Combine(RoamingDir, "layout.json");

    /// <summary>Accueil du lanceur d'applications (épingles et groupes).</summary>
    public string LauncherFile => Path.Combine(RoamingDir, "launcher.json");

    public string StorageDir => Path.Combine(RoamingDir, "storage");

    public string UserWidgetsDir => Path.Combine(RoamingDir, "widgets");

    public string LogsDir => Path.Combine(LocalDir, "logs");

    public string WebViewDataDir => Path.Combine(LocalDir, "WebView2");

    public string CacheDir => Path.Combine(LocalDir, "cache");

    /// <summary>Agendas importés depuis un fichier .ics (copies gardées par Haayaa).</summary>
    public string CalendarsDir => Path.Combine(RoamingDir, "calendars");

    /// <summary>Dernière version téléchargée des agendas par abonnement (affichage hors ligne).</summary>
    public string CalendarCacheDir => Path.Combine(CacheDir, "calendars");

    public string BuiltInWidgetsDir => Path.Combine(InstallDir, "widgets");

    public string RuntimeDir => Path.Combine(InstallDir, "Runtime");

    /// <summary>
    /// Crée les chemins par défaut. <paramref name="dataDirOverride"/> permet d'isoler toutes les données
    /// dans un dossier (tests automatisés, mode portable).
    /// </summary>
    public static AppPaths CreateDefault(string? dataDirOverride = null)
    {
        var install = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            var root = Path.GetFullPath(dataDirOverride);
            return new AppPaths(Path.Combine(root, "roaming"), Path.Combine(root, "local"), install);
        }

        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name);
        return new AppPaths(roaming, local, install);
    }

    /// <summary>Crée les dossiers de données s'ils n'existent pas.</summary>
    public void EnsureCreated()
    {
        foreach (var dir in new[] { RoamingDir, LocalDir, StorageDir, UserWidgetsDir, LogsDir, WebViewDataDir, CacheDir })
        {
            Directory.CreateDirectory(dir);
        }
    }
}
