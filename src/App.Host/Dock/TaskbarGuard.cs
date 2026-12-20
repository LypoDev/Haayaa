using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Taskbar;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Dock;

/// <summary>
/// Gardien de la barre des tâches : un petit Haayaa.exe séparé, sans fenêtre, lancé dès que Haayaa masque la barre des
/// tâches de Windows. Il attend la fin de l'instance principale ; si elle s'est arrêtée sans rétablir la barre (« Fin de
/// tâche » dans le Gestionnaire des tâches, arrêt forcé), il la rétablit aussitôt, sans attendre le lancement suivant.
/// <list type="bullet">
/// <item>Il est lancé par un intermédiaire qui se termine aussitôt : sans parent vivant, il ne fait pas partie du groupe
/// « Haayaa » du Gestionnaire des tâches, dont « Fin de tâche » arrête tous les processus d'un coup.</item>
/// <item>Il ne reçoit aucun handle de l'instance et ne retient aucun dossier de l'application ; en attente, il rend sa
/// mémoire au système. Il n'ouvre son journal qu'au moment d'agir.</item>
/// <item>Après un arrêt normal, l'état sauvegardé a disparu : il se termine sans rien faire.</item>
/// </list>
/// </summary>
public static class TaskbarGuard
{
    private static int s_started;
    private static string? s_dataDir;

    /// <summary>Dossier de données de l'instance (« --data-dir ») : le journal du gardien va avec le sien.</summary>
    public static void Configure(string? dataDir) => s_dataDir = dataDir;

    /// <summary>
    /// Lance le gardien, une seule fois par processus. Un échec n'est pas grave : la barre des tâches est alors rétablie
    /// au lancement suivant de Haayaa (ou avec « Haayaa.exe --restore-taskbar »).
    /// </summary>
    public static void EnsureStarted()
    {
        if (Interlocked.Exchange(ref s_started, 1) != 0)
        {
            return;
        }

        try
        {
            if (Environment.ProcessPath is not { } exe)
            {
                Log.Warn("[gardien] chemin de l'exécutable inconnu : gardien non lancé");
                return;
            }

            var command = new TaskbarGuardCommand(TaskbarGuardRole.Launcher, (uint)Environment.ProcessId,
                ProcessTools.CurrentCreationTime(), s_dataDir);
            var pid = ProcessTools.StartDetached(exe, command.ToArguments());
            if (pid == 0)
            {
                Log.Warn("[gardien] lancement impossible : la barre des tâches sera rétablie au prochain lancement en cas d'arrêt forcé");
                return;
            }

            Log.Info($"[gardien] lancé (intermédiaire {pid}) : la barre des tâches sera rétablie même après un arrêt forcé");
        }
        catch (Exception ex)
        {
            Log.Warn("[gardien] lancement impossible", ex);
        }
    }

    /// <summary>
    /// Si les arguments sont ceux d'un processus gardien, exécute son rôle et renvoie vrai. Appelé en tout premier
    /// (avant WPF et avant Velopack : ce processus ne doit jamais appliquer de mise à jour).
    /// </summary>
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (TaskbarGuardCommand.TryParse(args) is not { } command)
        {
            return false;
        }

        try
        {
            exitCode = command.Role == TaskbarGuardRole.Launcher ? Launch(command) : Guard(command);
        }
        catch (Exception)
        {
            exitCode = 1; // processus invisible : jamais de boîte de dialogue
        }

        return true;
    }

    private static int Launch(TaskbarGuardCommand command) =>
        Environment.ProcessPath is { } exe && ProcessTools.StartDetached(exe, command.As(TaskbarGuardRole.Guard).ToArguments()) != 0 ? 0 : 2;

    private static int Guard(TaskbarGuardCommand command)
    {
        var exitCode = ProcessTools.WaitForExit(command.ParentId, command.ParentCreationTime, ProcessTools.TrimWorkingSet);
        if (!File.Exists(TaskbarReplacement.StateFile))
        {
            return 0; // arrêt normal : la barre des tâches a déjà été rétablie
        }

        Log.Initialize(AppPaths.CreateDefault(command.DataDir).LogsDir);
        try
        {
            var what = exitCode is { } code
                ? $"Haayaa s'est arrêté (code {code}) sans rétablir la barre des tâches"
                : "Haayaa n'est plus en cours et la barre des tâches est restée masquée";

            // Le signal « barre masquée » de l'instance arrêtée disparaît avec elle : un instant de marge.
            WaitUntil(() => !TaskbarReplacement.IsHeldElsewhere(), TimeSpan.FromSeconds(2));

            // Explorateur en cours de redémarrage : sans sa barre, son réglage d'origine ne pourrait pas être rendu.
            WaitUntil(() => WindowsTaskbar.Primary != IntPtr.Zero, TimeSpan.FromSeconds(30));

            if (TaskbarReplacement.RecoverIfNeeded(TaskbarReplacement.StateFile))
            {
                Log.Warn($"[gardien] {what} : barre des tâches de Windows rétablie");
            }
            else
            {
                Log.Info($"[gardien] {what}, mais une autre instance la masque désormais : rien à faire");
            }
        }
        finally
        {
            Log.Shutdown();
        }

        return 0;
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (!condition() && Environment.TickCount64 < end)
        {
            Thread.Sleep(100);
        }
    }
}
