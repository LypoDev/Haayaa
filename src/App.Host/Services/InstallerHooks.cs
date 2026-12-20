using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Host.Dock;
using Haayaa.Native.Interop;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Services;

/// <summary>
/// Étapes de l'installateur (Velopack) qui concernent Haayaa lui-même. Elles s'exécutent dans un processus Haayaa.exe
/// lancé par l'installateur, sans interface, et doivent se terminer en moins de 30 secondes.
/// </summary>
public static class InstallerHooks
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Haayaa installé (installateur ou archive portable) : le programme de mise à jour Update.exe se trouve dans le
    /// dossier parent de celui de l'application (…\HaayaaApp\current\Haayaa.exe). Faux pour une version compilée depuis
    /// les sources, qui n'utilise alors pas du tout Velopack (ni journal, ni recherche de mises à jour).
    /// </summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe"));

    /// <summary>
    /// Avant la désinstallation : fermeture normale de Haayaa s'il est en cours (il rétablit lui-même la barre des
    /// tâches), barre rétablie si elle était restée masquée, lancement avec Windows retiré. Une autre copie de Haayaa
    /// (compilée depuis les sources, par exemple) n'est jamais touchée.
    /// </summary>
    public static void BeforeUninstall()
    {
        Log.Initialize(AppPaths.CreateDefault().LogsDir);
        try
        {
            var exe = Environment.ProcessPath;
            Log.Info($"[installation] désinstallation de {AppInfo.DisplayName} {AppInfo.Version}");
            StopRunningInstance(exe);

            if (!TaskbarReplacement.IsHeldElsewhere())
            {
                var recovered = TaskbarReplacement.RecoverIfNeeded(TaskbarReplacement.StateFile);
                WindowsTaskbar.SetVisible(true);
                Log.Info($"[installation] barre des tâches de Windows : {(recovered ? "rétablie" : "déjà dans son état d'origine")}");
            }

            if (StartupRegistration.RemoveIfTargets(exe))
            {
                Log.Info("[installation] lancement avec Windows retiré");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[installation] préparation de la désinstallation incomplète", ex);
        }
        finally
        {
            Log.Shutdown();
        }
    }

    /// <summary>Ferme l'instance de cette installation si elle est en cours, et attend sa fin.</summary>
    private static void StopRunningInstance(string? exe)
    {
        if (exe is null)
        {
            return;
        }

        var window = IntPtr.Zero;
        while ((window = User32.FindWindowEx(IntPtr.Zero, window, MessageWindow.ClassName, null)) != IntPtr.Zero)
        {
            User32.GetWindowThreadProcessId(window, out var pid);
            if (!string.Equals(Kernel32.GetProcessImagePath(pid), exe, StringComparison.OrdinalIgnoreCase))
            {
                continue; // une autre copie de Haayaa : pas concernée
            }

            User32.PostMessage(window, MessageWindow.WM_QUIT_INSTANCE, IntPtr.Zero, IntPtr.Zero);
            var stopped = ProcessTools.WaitForExit(pid, StopTimeout);
            Log.Info($"[installation] Haayaa en cours (PID {pid}) : {(stopped ? "fermé normalement" : "toujours ouvert après 15 s")}");
        }
    }
}
