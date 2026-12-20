using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>Contenu d'un raccourci Windows (.lnk).</summary>
/// <param name="TargetPath">Cible (vide pour les raccourcis vers une application du Store).</param>
/// <param name="AppUserModelId">Identifiant d'application porté par le raccourci, s'il existe.</param>
public sealed record ShellLinkInfo(string? TargetPath, string? Arguments, string? WorkingDirectory, string? AppUserModelId);

/// <summary>Lecture des raccourcis (.lnk) via IShellLinkW.</summary>
public static class ShellLinks
{
    /// <summary>Lit un raccourci (null si illisible).</summary>
    public static ShellLinkInfo? Read(string lnkPath)
    {
        object? obj = null;
        try
        {
            obj = new ShellLinkCoClass();
            ((IPersistFile)obj).Load(lnkPath, 0); // STGM_READ
            var link = (IShellLinkW)obj;

            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            var target = sb.ToString();
            sb.Clear();
            link.GetArguments(sb, sb.Capacity);
            var args = sb.ToString();
            sb.Clear();
            link.GetWorkingDirectory(sb, sb.Capacity);
            var dir = sb.ToString();
            var aumid = obj is IPropertyStore store ? Shell32.GetString(store, Shell32.PKEY_AppUserModel_ID) : null;

            return new ShellLinkInfo(NullIfEmpty(target), NullIfEmpty(args), NullIfEmpty(dir), NullIfEmpty(aumid));
        }
        catch (Exception ex)
        {
            Log.Debug($"[raccourcis] {lnkPath} : {ex.Message}");
            return null;
        }
        finally
        {
            if (obj is not null)
            {
                Marshal.ReleaseComObject(obj);
            }
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
