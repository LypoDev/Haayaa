using System.Runtime.InteropServices;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Taskbar;

/// <summary>Fenêtre d'application telle que la barre des tâches de Windows l'afficherait.</summary>
/// <param name="ProcessPath">Exécutable de l'application (pour une application du Store : celui de l'application, pas d'ApplicationFrameHost).</param>
/// <param name="AppUserModelId">
/// Identifiant d'application (regroupement) : celui que déclare la fenêtre, sinon celui que le processus tient de son
/// paquet (application du Store ou MSIX), comme le fait la barre des tâches. Null pour un programme de bureau classique
/// qui n'en déclare pas.
/// </param>
/// <param name="AppUserModelIdFromPackage">L'identifiant vient du paquet du processus, pas de la fenêtre.</param>
public sealed record TaskWindow(IntPtr Handle, string Title, uint ProcessId, string? ProcessPath, string? AppUserModelId, bool IsMinimized,
    bool AppUserModelIdFromPackage = false)
{
    /// <summary>Clé de regroupement : identifiant d'application (fenêtre ou paquet), sinon chemin de l'exécutable.</summary>
    public string GroupKey => AppUserModelId is { Length: > 0 } id
        ? "aumid:" + id.ToLowerInvariant()
        : "path:" + (ProcessPath ?? "pid:" + ProcessId).ToLowerInvariant();
}

/// <summary>
/// Énumération et pilotage des fenêtres d'applications (mêmes règles que la barre des tâches) :
/// visibles, non masquées par DWM (autres bureaux virtuels, applications suspendues), sans propriétaire
/// ni style « fenêtre outil » (sauf WS_EX_APPWINDOW).
/// </summary>
public static class TaskbarWindows
{
    private static readonly HashSet<string> s_ignoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", // interfaces du shell (Démarrer, recherche…) ; les applications du Store ont un ApplicationFrameWindow
    };

    /// <summary>Vrai si la fenêtre apparaîtrait dans la barre des tâches.</summary>
    public static bool IsTaskbarWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd))
        {
            return false;
        }

        var ex = unchecked((uint)(long)User32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE));
        if ((ex & Win32.WS_EX_APPWINDOW) == 0)
        {
            if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 || (ex & Win32.WS_EX_NOACTIVATE) != 0)
            {
                return false;
            }

            if (User32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero)
            {
                return false;
            }
        }

        if (IsCloaked(hwnd) || Shell32.GetProp(hwnd, "ITaskList_Deleted") != IntPtr.Zero)
        {
            return false;
        }

        return !s_ignoredClasses.Contains(User32.GetClassNameOf(hwnd));
    }

    /// <summary>Fenêtres d'applications, de la plus haute à la plus basse dans l'ordre Z.</summary>
    public static List<IntPtr> Enumerate()
    {
        var list = new List<IntPtr>();
        User32.EnumWindows((h, _) =>
        {
            if (IsTaskbarWindow(h))
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Décrit une fenêtre (titre, processus, identifiant d'application).</summary>
    public static TaskWindow Describe(IntPtr hwnd)
    {
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        var path = Kernel32.GetProcessImagePath(pid);
        var appPid = pid;

        // Application du Store : le cadre appartient à ApplicationFrameHost.exe, l'application réelle à la CoreWindow enfant.
        if (path is not null && path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var corePid = FindCoreWindowProcess(hwnd, pid);
            if (corePid != 0)
            {
                appPid = corePid;
                path = Kernel32.GetProcessImagePath(corePid) ?? path;
            }
        }

        // Identifiant déclaré par la fenêtre, sinon celui du paquet : une application MSIX (Claude…) n'en déclare
        // souvent aucun sur ses fenêtres, et la barre des tâches la reconnaît alors par l'identité de son processus.
        var aumid = GetAppUserModelId(hwnd);
        var fromPackage = false;
        if (aumid is null && Kernel32.GetPackageAppUserModelId(appPid) is { } packageAumid)
        {
            aumid = packageAumid;
            fromPackage = true;
        }

        return new TaskWindow(hwnd, User32.GetWindowTitle(hwnd), pid, path, aumid, User32.IsIconic(hwnd), fromPackage);
    }

    /// <summary>Identifiant d'application (System.AppUserModel.ID) d'une fenêtre, s'il a été défini.</summary>
    public static string? GetAppUserModelId(IntPtr hwnd)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = Shell32.IID_IPropertyStore;
            if (Shell32.SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store is null)
            {
                return null;
            }

            var id = Shell32.GetString(store, Shell32.PKEY_AppUserModel_ID);
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (store is not null)
            {
                Marshal.ReleaseComObject(store);
            }
        }
    }

    /// <summary>Icône de la fenêtre (HICON appartenant à la fenêtre : ne pas détruire), ou zéro.</summary>
    public static IntPtr GetWindowIcon(IntPtr hwnd)
    {
        foreach (var kind in new[] { Win32.ICON_BIG, Win32.ICON_SMALL2, Win32.ICON_SMALL })
        {
            if (User32.SendMessageTimeout(hwnd, Win32.WM_GETICON, new IntPtr(kind), IntPtr.Zero,
                    Win32.SMTO_ABORTIFHUNG | Win32.SMTO_BLOCK, 100, out var icon) != IntPtr.Zero && icon != IntPtr.Zero)
            {
                return icon;
            }
        }

        var cls = User32.GetClassLongPtr(hwnd, Win32.GCLP_HICON);
        return cls != IntPtr.Zero ? cls : User32.GetClassLongPtr(hwnd, Win32.GCLP_HICONSM);
    }

    /// <summary>Met la fenêtre au premier plan (en la restaurant si elle est réduite).</summary>
    public static void Activate(IntPtr hwnd)
    {
        if (User32.IsIconic(hwnd))
        {
            Shell32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
        }

        if (!User32.SetForegroundWindow(hwnd))
        {
            User32.SwitchToThisWindow(hwnd, true);
        }
    }

    /// <summary>Réduit la fenêtre (la suivante dans l'ordre Z est activée).</summary>
    public static void Minimize(IntPtr hwnd) => Shell32.ShowWindowAsync(hwnd, Win32.SW_MINIMIZE);

    /// <summary>Demande la fermeture de la fenêtre, comme le bouton « Fermer » de sa barre de titre.</summary>
    public static void Close(IntPtr hwnd) => User32.PostMessage(hwnd, Win32.WM_SYSCOMMAND, new IntPtr(Win32.SC_CLOSE), IntPtr.Zero);

    /// <summary>Vrai si la fenêtre occupe tout son écran (jeu, vidéo ou présentation en plein écran).</summary>
    public static bool IsFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd))
        {
            return false;
        }

        var cls = User32.GetClassNameOf(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return false;
        }

        if (!User32.GetWindowRect(hwnd, out var r))
        {
            return false;
        }

        var mon = User32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!User32.GetMonitorInfo(mon, ref mi))
        {
            return false;
        }

        var m = mi.rcMonitor;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom)
        {
            return false;
        }

        // Une fenêtre agrandie couvre aussi tout l'écran quand la barre des tâches se masque automatiquement :
        // elle n'est considérée « plein écran » que si elle n'a plus de barre de titre.
        var style = (long)User32.GetWindowLongPtr(hwnd, Win32.GWL_STYLE);
        return !User32.IsZoomed(hwnd) || (style & Win32.WS_CAPTION) != Win32.WS_CAPTION;
    }

    internal static bool IsCloaked(IntPtr hwnd) =>
        Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static uint FindCoreWindowProcess(IntPtr frame, uint framePid)
    {
        uint found = 0;
        User32.EnumChildWindows(frame, (child, _) =>
        {
            if (User32.GetClassNameOf(child) == "Windows.UI.Core.CoreWindow")
            {
                User32.GetWindowThreadProcessId(child, out var pid);
                if (pid != 0 && pid != framePid)
                {
                    found = pid;
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }
}
