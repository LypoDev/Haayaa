namespace Haayaa.Core;

/// <summary>
/// Informations globales sur l'application. Le nom est centralisé ici :
/// le changer suffit pour renommer les dossiers de données, le mutex, les classes de fenêtres, etc.
/// </summary>
public static class AppInfo
{
    /// <summary>Nom technique de l'application (dossiers %APPDATA%, mutex, classes de fenêtres).</summary>
    public const string Name = "Haayaa";

    /// <summary>Nom affiché dans l'interface.</summary>
    public const string DisplayName = "Haayaa";

    /// <summary>Origine HTTPS virtuelle servant le contenu d'un widget (fichiers de son dossier).</summary>
    public const string WidgetOrigin = "https://widget.haayaa.example";

    /// <summary>Origine HTTPS virtuelle servant les ressources partagées de l'application (SDK, fonds flous).</summary>
    public const string AppOrigin = "https://app.haayaa.example";

    /// <summary>Dépôt du projet : code source et publications (mises à jour).</summary>
    public const string RepositoryUrl = "https://github.com/LypoDev/Haayaa";

    /// <summary>Galerie de widgets à télécharger : branche « gallery » du dépôt.</summary>
    public const string GalleryUrl = "https://raw.githubusercontent.com/LypoDev/Haayaa/gallery/";

    /// <summary>Version de l'application (x.y.z).</summary>
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var v = typeof(AppInfo).Assembly.GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }
}
