using System.IO.Compression;
using Haayaa.Core.Diagnostics;

namespace Haayaa.Core.Widgets;

/// <summary>Widget préparé pour l'installation (copié dans un dossier temporaire et validé).</summary>
public sealed class StagedWidget : IDisposable
{
    internal StagedWidget(WidgetPackage package, string stagingRoot, WidgetPackage? existing)
    {
        Package = package;
        StagingRoot = stagingRoot;
        Existing = existing;
    }

    /// <summary>Widget à installer (chargé depuis le dossier temporaire).</summary>
    public WidgetPackage Package { get; }

    /// <summary>Version déjà installée (mise à jour), si elle existe.</summary>
    public WidgetPackage? Existing { get; }

    internal string StagingRoot { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(StagingRoot))
            {
                Directory.Delete(StagingRoot, recursive: true);
            }
        }
        catch (Exception)
        {
            // Dossier temporaire : sans importance.
        }
    }
}

/// <summary>
/// Installe des widgets tiers depuis un dossier ou une archive .zip, dans %APPDATA%\Haayaa\widgets\&lt;id&gt;.
/// L'archive est extraite avec contrôle des chemins (« zip slip ») et des tailles.
/// </summary>
public sealed class WidgetInstaller
{
    public const long MaxPackageBytes = 64L * 1024 * 1024;
    public const int MaxEntries = 4000;

    private readonly WidgetCatalog _catalog;
    private readonly string _userDir;
    private readonly string _stagingDir;

    public WidgetInstaller(WidgetCatalog catalog, string userWidgetsDir, string tempDir)
    {
        _catalog = catalog;
        _userDir = userWidgetsDir;
        _stagingDir = Path.Combine(tempDir, "staging");
    }

    /// <summary>Copie et valide un widget (dossier contenant manifest.json, ou archive .zip).</summary>
    public StagedWidget Stage(string source)
    {
        var staging = Path.Combine(_stagingDir, Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(staging);
        try
        {
            if (File.Exists(source) && string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtractZip(source, staging);
            }
            else if (Directory.Exists(source))
            {
                CopyDirectory(source, staging);
            }
            else if (File.Exists(source) && string.Equals(Path.GetFileName(source), "manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                CopyDirectory(Path.GetDirectoryName(source)!, staging);
            }
            else
            {
                throw new WidgetPackageException("Choisissez un dossier de widget (contenant manifest.json) ou une archive .zip.");
            }

            var root = FindPackageRoot(staging)
                       ?? throw new WidgetPackageException("Aucun fichier manifest.json trouvé dans ce widget.");
            var package = WidgetPackage.Load(root, isBuiltIn: false);

            var existing = _catalog.Find(package.Id);
            if (existing is { IsBuiltIn: true })
            {
                throw new WidgetPackageException($"L'identifiant « {package.Id} » est réservé par un widget intégré.");
            }

            return new StagedWidget(package, staging, existing);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>Installe le widget préparé (remplace une version précédente) et recharge le catalogue.</summary>
    /// <param name="fromGallery">Vient de la galerie : Haayaa pourra le mettre à jour.</param>
    public WidgetPackage Commit(StagedWidget staged, bool fromGallery = false)
    {
        var target = Path.Combine(_userDir, SafeFolderName(staged.Package.Id));
        var backup = target + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        Directory.CreateDirectory(_userDir);
        if (Directory.Exists(target))
        {
            Directory.Move(target, backup);
        }

        try
        {
            CopyDirectory(staged.Package.RootPath, target);
            File.Delete(Path.Combine(target, WidgetPackage.GalleryMarker)); // jamais celui d'une archive
            if (fromGallery)
            {
                File.WriteAllText(Path.Combine(target, WidgetPackage.GalleryMarker), staged.Package.Manifest.Version);
            }
        }
        catch
        {
            TryDelete(target);
            if (Directory.Exists(backup))
            {
                Directory.Move(backup, target);
            }

            throw;
        }

        TryDelete(backup);
        staged.Dispose();
        Log.Info($"[installation] {staged.Package} installé dans {target}");
        _catalog.Reload(only: staged.Package.Id);
        return _catalog.Find(staged.Package.Id) ?? WidgetPackage.Load(target, isBuiltIn: false);
    }

    /// <summary>Désinstalle un widget tiers (supprime son dossier) et recharge le catalogue.</summary>
    public void Uninstall(string widgetId)
    {
        var package = _catalog.Find(widgetId);
        if (package is null || package.IsBuiltIn)
        {
            throw new WidgetPackageException("Seuls les widgets installés par l'utilisateur peuvent être désinstallés.");
        }

        var root = Path.GetFullPath(package.RootPath);
        var userRoot = Path.GetFullPath(_userDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!root.StartsWith(userRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new WidgetPackageException("Ce widget n'est pas dans le dossier des widgets installés.");
        }

        Directory.Delete(root, recursive: true);
        Log.Info($"[installation] {package} désinstallé");
        _catalog.Reload(only: package.Id);
    }

    private static string? FindPackageRoot(string staging)
    {
        if (File.Exists(Path.Combine(staging, "manifest.json")))
        {
            return staging;
        }

        // Archive contenant un unique dossier de premier niveau.
        var dirs = Directory.GetDirectories(staging);
        if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], "manifest.json")))
        {
            return dirs[0];
        }

        return null;
    }

    private static void ExtractZip(string zipPath, string destination)
    {
        var destRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxEntries)
        {
            throw new WidgetPackageException($"Archive trop volumineuse ({archive.Entries.Count} fichiers).");
        }

        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(destRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new WidgetPackageException($"Chemin interdit dans l'archive : {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            total += entry.Length;
            if (total > MaxPackageBytes)
            {
                throw new WidgetPackageException($"Archive trop volumineuse (plus de {MaxPackageBytes / (1024 * 1024)} Mo).");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        var src = Path.GetFullPath(source);
        long total = 0;
        var count = 0;
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue; // pas de liens symboliques
            }

            total += info.Length;
            if (++count > MaxEntries || total > MaxPackageBytes)
            {
                throw new WidgetPackageException("Dossier de widget trop volumineux.");
            }

            var relative = Path.GetRelativePath(src, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static string SafeFolderName(string id) =>
        string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }
}
