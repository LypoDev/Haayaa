using System.Text.Json;
using Haayaa.Core.IO;

namespace Haayaa.Core.Widgets;

/// <summary>Erreur de chargement d'un widget (manifest invalide, fichiers manquants…).</summary>
public sealed class WidgetPackageException : Exception
{
    public WidgetPackageException(string message)
        : base(message)
    {
    }

    public WidgetPackageException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Un widget installé : son manifest et son dossier.</summary>
public sealed class WidgetPackage
{
    private WidgetPackage(WidgetManifest manifest, string rootPath, bool isBuiltIn, IReadOnlyList<string> warnings)
    {
        Manifest = manifest;
        RootPath = rootPath;
        IsBuiltIn = isBuiltIn;
        Warnings = warnings;
    }

    public WidgetManifest Manifest { get; }

    /// <summary>Chemin complet du dossier du widget.</summary>
    public string RootPath { get; }

    /// <summary>Widget fourni avec l'application (dossier « widgets » à côté de l'exécutable).</summary>
    public bool IsBuiltIn { get; }

    public IReadOnlyList<string> Warnings { get; }

    public string Id => Manifest.Id;

    /// <summary>Téléchargé depuis la galerie : Haayaa le tient à jour. Un widget installé à la main n'est jamais remplacé.</summary>
    public bool IsFromGallery => File.Exists(Path.Combine(RootPath, GalleryMarker));

    /// <summary>Fichier laissé dans le dossier d'un widget de la galerie.</summary>
    internal const string GalleryMarker = ".gallery";

    /// <summary>Charge et valide un widget depuis son dossier.</summary>
    public static WidgetPackage Load(string folder, bool isBuiltIn)
    {
        var root = Path.GetFullPath(folder);
        var manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            throw new WidgetPackageException($"manifest.json introuvable dans « {root} ».");
        }

        WidgetManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<WidgetManifest>(File.ReadAllText(manifestPath), JsonDefaults.Files);
        }
        catch (JsonException ex)
        {
            throw new WidgetPackageException($"manifest.json invalide : {ex.Message}", ex);
        }

        var validation = ManifestValidator.Validate(manifest, root);
        if (!validation.IsValid)
        {
            throw new WidgetPackageException(string.Join(Environment.NewLine, validation.Errors));
        }

        return new WidgetPackage(manifest!, root, isBuiltIn, validation.Warnings);
    }

    /// <summary>
    /// Résout un chemin d'URL (« /css/style.css ») en fichier du dossier du widget.
    /// Renvoie null si le fichier n'existe pas ou sort du dossier (protection contre « ../ »).
    /// </summary>
    public string? ResolveFile(string urlPath)
    {
        string relative;
        try
        {
            relative = Uri.UnescapeDataString(urlPath ?? string.Empty).TrimStart('/');
        }
        catch (UriFormatException)
        {
            return null;
        }

        if (relative.Length == 0)
        {
            relative = Manifest.Entry;
        }

        if (relative.Contains('\0') || relative.Contains(':'))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(RootPath, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception)
        {
            return null;
        }

        var rootWithSep = RootPath.EndsWith(Path.DirectorySeparatorChar) ? RootPath : RootPath + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return File.Exists(full) ? full : null;
    }

    public override string ToString() => $"{Manifest.Name} ({Id} {Manifest.Version})";
}
