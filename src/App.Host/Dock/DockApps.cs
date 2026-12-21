using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Native.Shell;
using Haayaa.Native.Taskbar;

namespace Haayaa.Host.Dock;

/// <summary>
/// Épingle du dock résolue : nom affiché, source de l'icône et critères de correspondance avec les fenêtres ouvertes
/// (identifiant d'application, sinon exécutable cible).
/// </summary>
public sealed class ResolvedPin
{
    private ResolvedPin(DockPin pin, string name, string iconSource, string? targetPath, string? appId, bool exists)
    {
        Pin = pin;
        Name = name;
        IconSource = iconSource;
        TargetPath = targetPath;
        AppId = appId;
        Exists = exists;
    }

    public DockPin Pin { get; }

    public string Name { get; }

    /// <summary>Élément du shell dont on affiche l'icône.</summary>
    public string IconSource { get; }

    /// <summary>Exécutable lancé (pour reconnaître ses fenêtres), s'il est connu.</summary>
    public string? TargetPath { get; }

    /// <summary>Identifiant d'application (AUMID), s'il est connu.</summary>
    public string? AppId { get; }

    /// <summary>Faux si le fichier épinglé n'existe plus.</summary>
    public bool Exists { get; }

    /// <summary>Vrai si la fenêtre appartient à cette application (mêmes règles que la barre des tâches).</summary>
    public bool Matches(TaskWindow w)
    {
        if (AppId is not null && w.AppUserModelId is not null)
        {
            if (string.Equals(AppId, w.AppUserModelId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Identifiants déclarés différents (profils d'un même navigateur…) : applications distinctes. Celui du
            // paquet, lui, n'empêche pas un raccourci vers le même exécutable de reconnaître la fenêtre.
            if (!w.AppUserModelIdFromPackage)
            {
                return false;
            }
        }

        return TargetPath is not null && w.ProcessPath is not null &&
               string.Equals(TargetPath, w.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    public static ResolvedPin Resolve(DockPin pin)
    {
        var path = Environment.ExpandEnvironmentVariables(pin.Path ?? string.Empty);
        if (path.StartsWith(DockApps.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var appId = path[DockApps.AppsFolderPrefix.Length..];

            // Programme de bureau désigné par son chemin (« {dossier connu}\…\app.exe ») : reconnu par son exécutable.
            var expanded = KnownFolders.Expand(appId);
            if (expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(expanded))
            {
                return new ResolvedPin(pin, pin.Name ?? Path.GetFileNameWithoutExtension(expanded), path, expanded, null, File.Exists(expanded));
            }

            return new ResolvedPin(pin, pin.Name ?? appId, path, null, appId, exists: true);
        }

        var exists = File.Exists(path);
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var link = exists ? ShellLinks.Read(path) : null;
            var target = link?.TargetPath is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : null;
            return new ResolvedPin(pin, pin.Name ?? Path.GetFileNameWithoutExtension(path), path, target, link?.AppUserModelId, exists);
        }

        var exe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
        return new ResolvedPin(pin, pin.Name ?? DockApps.DescribeFile(path), path, exe, null, exists);
    }
}

/// <summary>Outils du dock : import des épingles de la barre des tâches, lancement, noms d'applications.</summary>
public static class DockApps
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";

    private static readonly ConcurrentDictionary<string, string> s_names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fichiers acceptés par glisser-déposer pour être épinglés.</summary>
    public static bool IsPinnableFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms" or ".bat" or ".cmd";

    /// <summary>
    /// Épingles de la barre des tâches de Windows (raccourcis du dossier « User Pinned\TaskBar »), copiées dans
    /// <paramref name="copyDir"/> pour ne pas dépendre de la barre des tâches ensuite. L'Explorateur vient en premier.
    /// </summary>
    public static List<DockPin> ImportTaskbarPins(string copyDir)
    {
        var pins = new List<DockPin>();
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
        try
        {
            if (!Directory.Exists(source))
            {
                return pins;
            }

            Directory.CreateDirectory(copyDir);
            var links = Directory.GetFiles(source, "*.lnk")
                .OrderBy(f => IsExplorerLink(f) ? 0 : 1)
                .ThenBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase);
            foreach (var link in links)
            {
                var copy = Path.Combine(copyDir, Path.GetFileName(link));
                File.Copy(link, copy, overwrite: true);
                pins.Add(new DockPin { Path = copy, Name = Path.GetFileNameWithoutExtension(link) });
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[dock] import des épingles de la barre des tâches : " + ex.Message);
        }

        return pins;
    }

    /// <summary>Épingles proposées si la barre des tâches n'en fournit aucune.</summary>
    public static List<DockPin> DefaultPins()
    {
        var pins = new List<DockPin>();
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (File.Exists(explorer))
        {
            pins.Add(new DockPin { Path = explorer, Name = "Explorateur de fichiers" });
        }

        var edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        if (File.Exists(edge))
        {
            pins.Add(new DockPin { Path = edge, Name = "Microsoft Edge" });
        }

        pins.Add(new DockPin { Path = AppsFolderPrefix + "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", Name = "Paramètres" });
        return pins;
    }

    /// <summary>Épingle correspondant à une application ouverte.</summary>
    public static DockPin PinFor(TaskWindow w, string name)
    {
        if (w.AppUserModelId is { } id && IsPackagedApp(w))
        {
            return new DockPin { Path = AppsFolderPrefix + id, Name = name };
        }

        return new DockPin { Path = w.ProcessPath ?? string.Empty, Name = name };
    }

    /// <summary>Source d'icônes à essayer pour une application ouverte, de la meilleure à la moins bonne.</summary>
    public static IEnumerable<string> IconSourcesFor(TaskWindow w)
    {
        if (w.AppUserModelId is { } id && IsPackagedApp(w))
        {
            yield return AppsFolderPrefix + id;
        }

        if (w.ProcessPath is { } path)
        {
            yield return path;
        }
    }

    /// <summary>Commande pour ouvrir une nouvelle fenêtre d'une application ouverte (null si inconnue).</summary>
    public static string? LaunchPathFor(TaskWindow w) =>
        w.AppUserModelId is { } id && IsPackagedApp(w) ? AppsFolderPrefix + id : w.ProcessPath;

    /// <summary>Nom lisible d'une application ouverte : description de l'exécutable, sinon titre de la fenêtre.</summary>
    public static string DisplayNameFor(TaskWindow w)
    {
        if (w.ProcessPath is { } path && !path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            return DescribeFile(path);
        }

        return string.IsNullOrWhiteSpace(w.Title) ? "Application" : w.Title;
    }

    /// <summary>Description d'un fichier exécutable (« Bloc-notes »), sinon son nom.</summary>
    public static string DescribeFile(string path) => s_names.GetOrAdd(path, p =>
    {
        try
        {
            if (File.Exists(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var info = FileVersionInfo.GetVersionInfo(p);
                var name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name.Trim();
                }
            }
        }
        catch (Exception)
        {
            // Nom de fichier en repli.
        }

        return Path.GetFileNameWithoutExtension(p);
    });

    /// <summary>Lance une application ou un raccourci comme le ferait l'Explorateur. Renvoie un message d'erreur, ou null.</summary>
    public static string? Launch(string path, string? arguments = null, bool asAdmin = false)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(path)) { UseShellExecute = true };
            if (asAdmin)
            {
                psi.Verb = "runas";
            }

            if (!string.IsNullOrWhiteSpace(arguments))
            {
                psi.Arguments = arguments;
            }

            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(psi.FileName) is { Length: > 0 } dir)
            {
                psi.WorkingDirectory = dir;
            }

            using var _ = Process.Start(psi);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return null; // ERROR_CANCELLED : élévation refusée par l'utilisateur
        }
        catch (Exception ex)
        {
            Log.Warn($"[dock] lancement de {path} impossible : {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>« Afficher le bureau » (réduit ou restaure toutes les fenêtres), comme le coin de la barre des tâches.</summary>
    public static void ToggleDesktop()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null)
            {
                return;
            }

            var shell = Activator.CreateInstance(type);
            try
            {
                type.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
            }
            finally
            {
                if (shell is not null)
                {
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[dock] « Afficher le bureau » impossible : " + ex.Message);
        }
    }

    private static bool IsPackagedApp(TaskWindow w) =>
        w.ProcessPath is null ||
        w.ProcessPath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) ||
        w.ProcessPath.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) ||
        w.ProcessPath.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsExplorerLink(string lnk)
    {
        var info = ShellLinks.Read(lnk);
        return info?.TargetPath is { } t && t.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase);
    }
}
