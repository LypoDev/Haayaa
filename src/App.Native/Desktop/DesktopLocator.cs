using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Desktop;

/// <summary>
/// Localise les fenêtres du bureau selon la technique « WorkerW » :
/// <list type="number">
/// <item>envoyer le message non documenté 0x052C à Progman, qui crée un WorkerW derrière les icônes ;</item>
/// <item>trouver ce WorkerW, dont l'emplacement dépend de la version de Windows (deux structures gérées).</item>
/// </list>
/// </summary>
public static class DesktopLocator
{
    /// <summary>Message non documenté demandant à Progman de créer le WorkerW du fond d'écran.</summary>
    private const uint WM_SPAWN_WORKERW = 0x052C;

    /// <summary>
    /// Tente de localiser le bureau jusqu'à l'expiration du délai (explorer.exe peut être en cours de démarrage).
    /// Renvoie null si le bureau reste introuvable.
    /// </summary>
    public static DesktopWindows? Locate(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        for (var attempt = 1; ; attempt++)
        {
            var result = TryLocate(attempt, allowFallback: DateTime.UtcNow >= deadline || attempt >= 6);
            if (result is not null)
            {
                return result;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            Thread.Sleep(250);
        }
    }

    private static DesktopWindows? TryLocate(int attempt, bool allowFallback)
    {
        var progman = User32.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            Log.Debug($"[bureau] tentative {attempt} : Progman introuvable (explorer.exe démarre ?)");
            return null;
        }

        SpawnWorkerW(progman, attempt);

        // --- Cas b) Windows 11 24H2+ : SHELLDLL_DefView ET WorkerW sont des enfants de Progman. ---
        var defViewInProgman = User32.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defViewInProgman != IntPtr.Zero)
        {
            var childWorker = User32.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (childWorker != IntPtr.Zero)
            {
                return Build(progman, defViewInProgman, progman, childWorker, DesktopStructure.ProgmanChildWorkerW);
            }
        }

        // --- Cas a) structure classique : la fenêtre de premier niveau contenant SHELLDLL_DefView est un WorkerW,
        //     et le WorkerW du fond d'écran est la fenêtre de premier niveau suivante dans l'ordre Z. ---
        IntPtr iconHost = IntPtr.Zero, defView = IntPtr.Zero;
        User32.EnumWindows((top, _) =>
        {
            var dv = User32.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero)
            {
                iconHost = top;
                defView = dv;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        if (defView == IntPtr.Zero)
        {
            Log.Debug($"[bureau] tentative {attempt} : SHELLDLL_DefView introuvable");
            return null;
        }

        if (iconHost != progman)
        {
            var worker = User32.FindWindowEx(IntPtr.Zero, iconHost, "WorkerW", null);
            if (worker != IntPtr.Zero)
            {
                return Build(progman, defView, iconHost, worker, DesktopStructure.Legacy);
            }
        }

        if (!allowFallback)
        {
            Log.Debug($"[bureau] tentative {attempt} : WorkerW pas encore disponible, nouvel essai");
            return null;
        }

        // --- Repli : pas de WorkerW, on utilise Progman (derrière SHELLDLL_DefView). ---
        Log.Warn("[bureau] aucun WorkerW trouvé après plusieurs tentatives : repli sur Progman");
        return Build(progman, defView, iconHost, progman, DesktopStructure.ProgmanOnly);
    }

    /// <summary>
    /// Envoie 0x052C à Progman. Sans effet si le WorkerW existe déjà.
    /// Les paramètres (0xD, 0) puis (0xD, 1) fonctionnent sur les versions récentes ; (0, 0) est la variante historique.
    /// </summary>
    private static void SpawnWorkerW(IntPtr progman, int attempt)
    {
        User32.SendMessageTimeout(progman, WM_SPAWN_WORKERW, new IntPtr(0xD), IntPtr.Zero, Win32.SMTO_NORMAL, 1000, out _);
        User32.SendMessageTimeout(progman, WM_SPAWN_WORKERW, new IntPtr(0xD), new IntPtr(1), Win32.SMTO_NORMAL, 1000, out _);
        if (attempt > 1)
        {
            User32.SendMessageTimeout(progman, WM_SPAWN_WORKERW, IntPtr.Zero, IntPtr.Zero, Win32.SMTO_NORMAL, 1000, out _);
        }
    }

    private static DesktopWindows Build(IntPtr progman, IntPtr defView, IntPtr iconHost, IntPtr wallpaperHost, DesktopStructure structure)
    {
        var listView = User32.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
        User32.GetWindowThreadProcessId(progman, out var pid);
        return new DesktopWindows
        {
            Progman = progman,
            DefView = defView,
            IconHost = iconHost,
            WallpaperHost = wallpaperHost,
            ListView = listView,
            Structure = structure,
            ExplorerProcessId = pid,
        };
    }
}
