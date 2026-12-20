using System.Windows;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Host.Dock;
using Haayaa.Host.Services;
using Haayaa.Native.Interop;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host;

/// <summary>Point d'entrée WPF : initialise le journal, la gestion des erreurs et démarre l'hôte.</summary>
public partial class App : Application
{
    private AppHost? _host;
    private SingleInstance? _singleInstance;

    /// <summary>Hôte de l'application (services, fenêtres).</summary>
    public static AppHost? Host => (Current as App)?._host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var options = CommandLineOptions.Parse(e.Args);
        if ((options.SelfTest || options.WidgetTests || options.RenderUiDir is not null) && options.DataDir is null)
        {
            // L'autotest et le rendu des fenêtres ne touchent jamais aux données réelles de l'utilisateur.
            options.UseDataDir(Path.Combine(Path.GetTempPath(), AppInfo.Name + "-diagnostic"));
        }

        var paths = AppPaths.CreateDefault(options.DataDir);
        paths.EnsureCreated();
        TaskbarGuard.Configure(options.DataDir);
        Log.Initialize(paths.LogsDir);
        Log.Info($"===== {AppInfo.DisplayName} {AppInfo.Version} — {Environment.OSVersion} (build {Environment.OSVersion.Version.Build}), " +
                 $".NET {Environment.Version}, arguments : {string.Join(' ', e.Args)}");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Exception non gérée (domaine)", args.ExceptionObject as Exception);

            // L'application va s'arrêter : la barre des tâches de Windows ne doit pas rester masquée.
            TaskbarReplacement.EmergencyRestore(TaskbarReplacement.StateFile);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Warn("Exception de tâche non observée", args.Exception);
            args.SetObserved();
        };

        if (options.RestoreTaskbar)
        {
            RestoreTaskbarAndExit();
            return;
        }

        // Une seule instance par session (sauf modes de test isolés).
        var isolated = options.SelfTest || options.WidgetTests || options.DumpDesktop || options.DataDir is not null;
        if (!isolated)
        {
            _singleInstance = new SingleInstance();
            if (!_singleInstance.IsFirstInstance)
            {
                Log.Info("Une instance est déjà en cours : activation de celle-ci puis fermeture.");
                _singleInstance.SignalFirstInstance();
                Shutdown(0);
                return;
            }

            // Version téléchargée lors d'une session précédente : installée maintenant (Haayaa redémarre aussitôt).
            UpdateService.ApplyPendingAtStartup(e.Args);
        }

        _host = new AppHost(options, paths);
        _ = StartHostAsync(_host);
    }

    /// <summary>« --restore-taskbar » : rétablit la barre des tâches (instance en cours comprise) puis quitte.</summary>
    private void RestoreTaskbarAndExit()
    {
        var running = User32.FindWindow(MessageWindow.ClassName, null);
        if (running != IntPtr.Zero)
        {
            User32.PostMessage(running, TaskbarReplacement.RestoreMessage, IntPtr.Zero, IntPtr.Zero);
        }

        var recovered = TaskbarReplacement.RecoverIfNeeded(TaskbarReplacement.StateFile);
        WindowsTaskbar.SetVisible(true);
        Log.Info($"[dock] --restore-taskbar : barre des tâches rétablie (état sauvegardé : {(recovered ? "oui" : "non")}, instance en cours : {(running != IntPtr.Zero ? "oui" : "non")})");
        Shutdown(0);
    }

    private async Task StartHostAsync(AppHost host)
    {
        try
        {
            var exitCode = await host.StartAsync();
            if (exitCode.HasValue)
            {
                Shutdown(exitCode.Value);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Échec du démarrage", ex);
            MessageBox.Show($"{AppInfo.DisplayName} n'a pas pu démarrer :\n\n{ex.Message}", AppInfo.DisplayName,
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _host?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Erreur pendant la fermeture", ex);
        }

        _singleInstance?.Dispose();
        Log.Info($"===== Fermeture (code {e.ApplicationExitCode})");
        Log.Shutdown();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Exception non gérée sur le thread UI", e.Exception);
        // On garde l'application en vie : un widget défaillant ne doit pas faire disparaître tout le bureau.
        e.Handled = true;
    }
}
