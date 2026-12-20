using System.Runtime.CompilerServices;
using Haayaa.Host.Dock;

namespace Haayaa.Host;

/// <summary>
/// Point d'entrée de Haayaa.exe. Les processus auxiliaires (gardien de la barre des tâches) sont traités en premier,
/// sans charger WPF ; tout autre lancement démarre l'application.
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

        return RunApplication();
    }

    // Méthode séparée : compiler Main ne charge pas les bibliothèques de WPF (le gardien reste léger).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
