using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Haayaa.Native.Shell;

/// <summary>
/// Chemins écrits par Windows avec un dossier connu en préfixe, par exemple
/// « {6D809377-6AF0-444B-8957-A3773F02200E}\Steam\steam.exe » (Program Files).
/// </summary>
public static class KnownFolders
{
    private static readonly Dictionary<Guid, string?> s_cache = new();

    /// <summary>Remplace un préfixe « {GUID}\ » de dossier connu par son chemin réel (chemin inchangé sinon).</summary>
    public static string Expand(string path)
    {
        if (path.Length > 39 && path[0] == '{' && path[37] == '}' && path[38] == '\\' && Guid.TryParse(path[..38], out var id) &&
            GetPath(id) is { } folder)
        {
            return Path.Combine(folder, path[39..]);
        }

        return path;
    }

    /// <summary>Chemin d'un dossier connu (null s'il n'existe pas sur cette machine).</summary>
    public static string? GetPath(Guid id)
    {
        lock (s_cache)
        {
            if (s_cache.TryGetValue(id, out var cached))
            {
                return cached;
            }
        }

        string? result = null;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0 && p != IntPtr.Zero)
        {
            result = Marshal.PtrToStringUni(p);
        }

        if (p != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(p);
        }

        lock (s_cache)
        {
            s_cache[id] = result;
        }

        return result;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}

/// <summary>Choix de Windows 11 pour une icône de notification (Paramètres › Barre des tâches › Autres icônes).</summary>
public sealed record NotifyIconPreference(string ExecutablePath, uint? Uid, Guid? IconGuid, bool? IsPromoted);

/// <summary>Lecture de HKCU\Control Panel\NotifyIconSettings (icônes affichées ou non dans la barre de Windows 11).</summary>
public static class NotifyIconPreferences
{
    public static List<NotifyIconPreference> Read()
    {
        var list = new List<NotifyIconPreference>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null)
            {
                return list;
            }

            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("ExecutablePath") is not string exe || string.IsNullOrWhiteSpace(exe))
                {
                    continue;
                }

                uint? uid = key.GetValue("UID") is int u ? unchecked((uint)u) : null;
                Guid? guid = key.GetValue("IconGuid") switch
                {
                    byte[] { Length: 16 } b => new Guid(b),
                    string s when Guid.TryParse(s, out var g) => g,
                    _ => null,
                };
                bool? promoted = key.GetValue("IsPromoted") is int p ? p != 0 : null;
                list.Add(new NotifyIconPreference(KnownFolders.Expand(exe), uid, guid, promoted));
            }
        }
        catch (Exception)
        {
            // Préférences facultatives.
        }

        return list;
    }

    /// <summary>Choix de Windows pour une icône (null si inconnu).</summary>
    public static bool? IsPromoted(IReadOnlyList<NotifyIconPreference> prefs, string? exePath, uint id, Guid? guid)
    {
        if (exePath is null)
        {
            return null;
        }

        var sameExe = prefs.Where(p => string.Equals(p.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase)).ToList();
        var match = sameExe.FirstOrDefault(p => guid is not null && p.IconGuid == guid)
                    ?? sameExe.FirstOrDefault(p => guid is null && p.Uid == id)
                    ?? (sameExe.Count == 1 ? sameExe[0] : null);
        return match?.IsPromoted;
    }
}
