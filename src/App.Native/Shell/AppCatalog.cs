using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Launcher;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>Application installée, telle que la liste le menu Démarrer (dossier « Applications » de Windows).</summary>
/// <param name="Id">Identifiant dans ce dossier : AUMID d'une application du Store, chemin d'un programme…</param>
/// <param name="TargetPath">Programme visé par le raccourci (applications de bureau), si connu.</param>
public sealed record InstalledApp(string Id, string Name, string? TargetPath)
{
    /// <summary>Nom à donner au shell pour l'ouvrir ou lire son icône.</summary>
    public string ParsingName => "shell:AppsFolder\\" + Id;

    /// <summary>Application empaquetée (Store, AUMID « famille!application ») : pas d'exécution en administrateur.</summary>
    public bool IsPackaged => Id.Contains('!');
}

/// <summary>
/// Liste des applications installées : contenu du dossier virtuel « Applications » (shell:AppsFolder), qui réunit les
/// raccourcis du menu Démarrer et les applications du Store. Les désinstalleurs, pages web et documents (aide,
/// « lisez-moi ») sont écartés, comme dans la liste « Toutes les applications » de Windows.
/// </summary>
public static class AppCatalog
{
    private const uint SIGDN_NORMALDISPLAY = 0;
    private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;
    private const int GPS_DEFAULT = 0;

    private static readonly Guid FOLDERID_AppsFolder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly Guid BHID_EnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IID_IEnumShellItems = new("70629033-E363-4A28-A567-0DB78006E6D7");
    private static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

    /// <summary>Lit la liste sur un thread STA dédié (objets du shell), triée par nom.</summary>
    public static Task<List<InstalledApp>> EnumerateAsync()
    {
        var tcs = new TaskCompletionSource<List<InstalledApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(Enumerate());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Haayaa.AppCatalog",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    /// <summary>Lit la liste (thread STA attendu), triée par nom.</summary>
    public static List<InstalledApp> Enumerate()
    {
        var started = Environment.TickCount64;
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        IntPtr folderPtr = IntPtr.Zero, enumPtr = IntPtr.Zero;
        try
        {
            var folderId = FOLDERID_AppsFolder;
            var iid = IID_IShellItem;
            Marshal.ThrowExceptionForHR(SHGetKnownFolderItem(ref folderId, 0, IntPtr.Zero, ref iid, out folderPtr));
            var folder = (IShellItem2)Marshal.GetObjectForIUnknown(folderPtr);
            try
            {
                var bhid = BHID_EnumItems;
                var iidEnum = IID_IEnumShellItems;
                Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out enumPtr));
            }
            finally
            {
                Marshal.ReleaseComObject(folder);
            }

            var items = (IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            try
            {
                while (items.Next(1, out var itemPtr, out var fetched) == 0 && fetched == 1 && itemPtr != IntPtr.Zero)
                {
                    try
                    {
                        var app = Read(itemPtr);
                        if (app is null || !IsApplication(app))
                        {
                            skipped++;
                            continue;
                        }

                        apps.TryAdd(app.Id, app);
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("[lanceur] élément illisible : " + ex.Message);
                    }
                    finally
                    {
                        Marshal.Release(itemPtr);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(items);
            }
        }
        finally
        {
            if (folderPtr != IntPtr.Zero)
            {
                Marshal.Release(folderPtr);
            }

            if (enumPtr != IntPtr.Zero)
            {
                Marshal.Release(enumPtr);
            }
        }

        var list = apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Log.Info($"[lanceur] {list.Count} application(s) installée(s), {skipped} élément(s) écarté(s) ({Environment.TickCount64 - started} ms)");
        return list;
    }

    /// <summary>Vrai pour une application (pas un désinstalleur, une page web ou un document).</summary>
    public static bool IsApplication(InstalledApp app) => AppNames.IsApplication(app.Id, app.Name, app.TargetPath);

    private static InstalledApp? Read(IntPtr itemPtr)
    {
        var item = (IShellItem2)Marshal.GetObjectForIUnknown(itemPtr);
        try
        {
            var name = DisplayName(item, SIGDN_NORMALDISPLAY);
            var id = DisplayName(item, SIGDN_PARENTRELATIVEPARSING);
            if (name is null || id is null)
            {
                return null;
            }

            string? target = null;
            var iid = Shell32.IID_IPropertyStore;
            if (item.GetPropertyStore(GPS_DEFAULT, ref iid, out var store) == 0 && store is not null)
            {
                try
                {
                    target = Shell32.GetString(store, PKEY_Link_TargetParsingPath);
                }
                finally
                {
                    Marshal.ReleaseComObject(store);
                }
            }

            return new InstalledApp(id, name.Trim(), string.IsNullOrWhiteSpace(target) ? null : KnownFolders.Expand(target));
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    private static string? DisplayName(IShellItem2 item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var p) != 0 || p == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    // ------------------------------------------------------------------ Déclarations COM (shobjidl_core.h)

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(ref Guid rfid, uint flags, IntPtr hToken, ref Guid riid, out IntPtr ppv);

    /// <summary>IShellItem2 (méthodes d'IShellItem comprises, dans l'ordre de la table virtuelle).</summary>
    [ComImport]
    [Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);

        [PreserveSig] int GetParent(out IntPtr ppsi);

        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);

        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

        [PreserveSig] int Compare(IntPtr psi, uint hint, out int piOrder);

        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);
    }

    [ComImport]
    [Guid("70629033-E363-4A28-A567-0DB78006E6D7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, out IntPtr rgelt, out uint pceltFetched);

        [PreserveSig] int Skip(uint celt);

        [PreserveSig] int Reset();

        [PreserveSig] int Clone(out IntPtr ppenum);
    }
}
