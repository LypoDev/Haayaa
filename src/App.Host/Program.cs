using System.Runtime.CompilerServices;
using Haayaa.Host.Dock;
using Haayaa.Host.Services;
using Velopack;

namespace Haayaa.Host;

/// <summary>
/// Point d'entrée de Haayaa.exe. Les processus auxiliaires (gardien de la barre des tâches) sont traités en premier,
/// sans charger WPF ; viennent ensuite les étapes de l'installateur (Velopack), puis l'application.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (TaskbarGuard.TryRun(args, out var guardExitCode))
        {
            return guardExitCode;
        }

        if (InstallerHooks.IsInstalled)
        {
            RunInstallerSteps();
        }

        return RunApplication();
    }

    /// <summary>
    /// Installation, mise à jour, désinstallation : l'installateur lance Haayaa.exe avec ses propres arguments, traités
    /// ici (le processus s'arrête ensuite). Une version téléchargée n'est pas installée ici mais par l'instance principale
    /// une fois seule (<see cref="UpdateService.ApplyPendingAtStartup"/>) : jamais depuis une seconde instance.
    /// « vpk pack » signale que Run() n'est pas au tout début de Main : c'est voulu, le gardien de la barre des tâches
    /// passe avant, sans charger Velopack.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunInstallerSteps() =>
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => InstallerHooks.BeforeUninstall())
            .Run();

    // Méthodes séparées : compiler Main ne charge ni WPF ni Velopack (le gardien reste léger).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
