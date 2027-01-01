using Haayaa.Core.Diagnostics;

namespace Haayaa.Core.Widgets;

/// <summary>
/// Catalogue des widgets installés : widgets intégrés (dossier « widgets » de l'application)
/// et widgets installés par l'utilisateur (%APPDATA%\Haayaa\widgets).
/// </summary>
public sealed class WidgetCatalog
{
    private readonly string _builtInDir;
    private readonly string _userDir;
    private readonly List<string> _extraDirs = new();
    private Dictionary<string, WidgetPackage> _packages = new(StringComparer.Ordinal);

    public WidgetCatalog(string builtInDir, string userDir)
    {
        _builtInDir = builtInDir;
        _userDir = userDir;
    }

    /// <summary>Déclenché après un rechargement.</summary>
    public event Action? Changed;

    /// <summary>Erreurs rencontrées lors du dernier chargement (dossier → message).</summary>
    public IReadOnlyDictionary<string, string> LoadErrors { get; private set; } = new Dictionary<string, string>();

    /// <summary>Widgets disponibles, triés par nom.</summary>
    public IReadOnlyList<WidgetPackage> Packages =>
        _packages.Values.OrderBy(p => p.Manifest.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public string UserWidgetsDir => _userDir;

    /// <summary>Ajoute un dossier supplémentaire de widgets « intégrés » (ex. widgets de diagnostic).</summary>
    public void AddBuiltInDirectory(string dir) => _extraDirs.Add(dir);

    public WidgetPackage? Find(string id) => _packages.TryGetValue(id, out var p) ? p : null;

    /// <summary>Recharge les deux sources. Un widget utilisateur ne peut pas remplacer un widget intégré.</summary>
    /// <param name="only">Seul ce widget a changé (installation) : les autres restent les mêmes et ne sont pas rechargés à l'écran.</param>
    public void Reload(string? only = null)
    {
        var packages = new Dictionary<string, WidgetPackage>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>();

        foreach (var dir in new[] { _builtInDir }.Concat(_extraDirs))
        {
            Scan(dir, isBuiltIn: true, packages, errors);
        }

        Scan(_userDir, isBuiltIn: false, packages, errors);

        foreach (var known in _packages.Values.Where(p => only is not null && p.Id != only))
        {
            if (packages.TryGetValue(known.Id, out var same) && same.RootPath == known.RootPath)
            {
                packages[known.Id] = known;
            }
        }

        _packages = packages;
        LoadErrors = errors;
        Log.Info($"[catalogue] {packages.Count} widget(s) : {string.Join(", ", packages.Keys.OrderBy(k => k))}");
        Changed?.Invoke();
    }

    private static void Scan(string root, bool isBuiltIn, Dictionary<string, WidgetPackage> packages, Dictionary<string, string> errors)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || name.StartsWith('_'))
            {
                continue;
            }

            if (!File.Exists(Path.Combine(dir, "manifest.json")))
            {
                continue;
            }

            try
            {
                var package = WidgetPackage.Load(dir, isBuiltIn);
                if (packages.TryGetValue(package.Id, out var existing))
                {
                    if (existing.IsBuiltIn && !isBuiltIn)
                    {
                        errors[dir] = $"L'identifiant « {package.Id} » est réservé par un widget intégré.";
                        Log.Warn($"[catalogue] {dir} ignoré : identifiant réservé « {package.Id} »");
                        continue;
                    }
                }

                packages[package.Id] = package;
                foreach (var w in package.Warnings)
                {
                    Log.Warn($"[catalogue] {package.Id} : {w}");
                }
            }
            catch (WidgetPackageException ex)
            {
                errors[dir] = ex.Message;
                Log.Warn($"[catalogue] widget ignoré ({dir}) : {ex.Message}");
            }
            catch (Exception ex)
            {
                errors[dir] = ex.Message;
                Log.Error($"[catalogue] erreur de lecture ({dir})", ex);
            }
        }
    }
}
