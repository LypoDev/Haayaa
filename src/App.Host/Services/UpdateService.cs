using System.Windows;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Velopack;
using Velopack.Sources;

namespace Haayaa.Host.Services;

/// <summary>
/// Mises à jour de la version installée (installateur ou archive portable) : recherche parmi les publications GitHub du
/// projet, téléchargement en arrière-plan, installation au démarrage suivant, ou tout de suite sur demande.
/// Une version compilée depuis les sources n'est jamais mise à jour.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    private readonly SettingsStore _settings;
    private readonly TrayIcon _tray;
    private readonly UpdateManager? _manager;
    private readonly DispatcherTimer _timer;
    private VelopackAsset? _ready;
    private bool _started;

    public UpdateService(SettingsStore settings, TrayIcon tray)
    {
        _settings = settings;
        _tray = tray;
        _manager = CreateManager();
        _ready = PendingUpdate(_manager);
        Status = _manager is null
            ? "Version compilée depuis les sources : seule la version installée se met à jour."
            : _ready is not null ? ReadyStatus(_ready) : "Pas encore vérifié depuis le démarrage de Haayaa.";

        _timer = new DispatcherTimer { Interval = FirstCheckDelay };
        _timer.Tick += OnTimer;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>État affiché dans les réglages.</summary>
    public string Status { get; private set; }

    /// <summary>Vrai pour une version installée : les mises à jour sont possibles.</summary>
    public bool IsSupported => _manager is not null;

    public bool IsChecking { get; private set; }

    /// <summary>Version téléchargée, prête à être installée (null sinon).</summary>
    public string? ReadyVersion => _ready?.Version?.ToString();

    /// <summary>L'état a changé (fil de l'interface).</summary>
    public event Action? Changed;

    /// <summary>
    /// Au démarrage, avant tout le reste (instance unique déjà acquise) : installe la version téléchargée lors d'une
    /// session précédente. Haayaa se ferme alors aussitôt et redémarre à jour ; sinon, la méthode revient sans rien faire.
    /// </summary>
    public static void ApplyPendingAtStartup(string[] args)
    {
        try
        {
            var manager = CreateManager();
            if (PendingUpdate(manager) is { } pending)
            {
                Log.Info($"[mises à jour] installation de la version {pending.Version}, téléchargée précédemment");
                manager!.ApplyUpdatesAndRestart(pending, args);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[mises à jour] installation au démarrage impossible", ex);
        }
    }

    /// <summary>Active la recherche automatique (si le réglage le permet).</summary>
    public void Start()
    {
        _started = true;
        if (_manager is null)
        {
            Log.Info("[mises à jour] version compilée depuis les sources : aucune recherche");
            return;
        }

        Log.Info($"[mises à jour] version {_manager.CurrentVersion} ({(_manager.IsPortable ? "portable" : "installée")}), " +
                 $"recherche automatique {(_settings.Current.General.CheckForUpdates ? "activée" : "désactivée")}");
        UpdateTimer();
    }

    /// <summary>Recherche une nouvelle version et la télécharge.</summary>
    public async Task CheckAsync()
    {
        if (_manager is null || IsChecking)
        {
            return;
        }

        if (_ready is not null)
        {
            SetStatus(ReadyStatus(_ready));
            return;
        }

        IsChecking = true;
        SetStatus("Recherche en cours…");
        try
        {
            var info = await _manager.CheckForUpdatesAsync();
            if (info is null)
            {
                SetStatus($"Haayaa est à jour (version {AppInfo.Version}, vérifié à {DateTime.Now:HH:mm}).");
                return;
            }

            var target = info.TargetFullRelease;
            Log.Info($"[mises à jour] version {target.Version} disponible : téléchargement");
            SetStatus($"Téléchargement de la version {target.Version}…");
            var dispatcher = Application.Current.Dispatcher;
            await _manager.DownloadUpdatesAsync(info, percent =>
                dispatcher.InvokeAsync(() => SetStatus($"Téléchargement de la version {target.Version}… {percent} %")));

            _ready = target;
            SetStatus(ReadyStatus(target));
            Log.Info($"[mises à jour] version {target.Version} téléchargée : installation au prochain démarrage");
            _tray.ShowNotification($"{AppInfo.DisplayName} {target.Version} est prête",
                "Elle s'installera au prochain démarrage. Pour l'installer tout de suite : Réglages › À propos.");
        }
        catch (Exception ex)
        {
            Log.Warn("[mises à jour] recherche impossible : " + ex.Message);
            SetStatus("Impossible de vérifier les mises à jour (connexion ?). Nouvel essai plus tard.");
        }
        finally
        {
            IsChecking = false;
            UpdateTimer(); // version prête : plus de recherche
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Installe la version téléchargée : Haayaa se ferme normalement (barre des tâches rétablie), le programme de mise
    /// à jour attend sa fermeture, remplace les fichiers, puis relance Haayaa.
    /// </summary>
    public void RestartAndInstall()
    {
        if (_manager is null || _ready is null)
        {
            return;
        }

        try
        {
            Log.Info($"[mises à jour] redémarrage pour installer la version {_ready.Version}");
            _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: true, Environment.GetCommandLineArgs().Skip(1).ToArray());
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            Log.Warn("[mises à jour] installation impossible", ex);
            SetStatus("L'installation n'a pas pu démarrer : elle sera retentée au prochain démarrage.");
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _settings.Changed -= OnSettingsChanged;
    }

    private static UpdateManager? CreateManager()
    {
        if (!InstallerHooks.IsInstalled)
        {
            return null;
        }

        try
        {
            var manager = new UpdateManager(new GithubSource(AppInfo.RepositoryUrl, null, false));
            return manager.IsInstalled ? manager : null;
        }
        catch (Exception ex)
        {
            Log.Debug("[mises à jour] indisponibles : " + ex.Message);
            return null;
        }
    }

    private static VelopackAsset? PendingUpdate(UpdateManager? manager)
    {
        try
        {
            return manager?.UpdatePendingRestart;
        }
        catch (Exception ex)
        {
            Log.Debug("[mises à jour] état local illisible : " + ex.Message);
            return null;
        }
    }

    private static string ReadyStatus(VelopackAsset asset) =>
        $"La version {asset.Version} est téléchargée : elle s'installera au prochain démarrage de Haayaa.";

    private void OnTimer(object? sender, EventArgs e)
    {
        _timer.Interval = CheckInterval;
        if (_settings.Current.General.CheckForUpdates)
        {
            _ = CheckAsync();
        }
    }

    private void OnSettingsChanged(AppSettings settings) => UpdateTimer();

    private void UpdateTimer()
    {
        var enabled = _started && _manager is not null && _settings.Current.General.CheckForUpdates && _ready is null;
        if (enabled && !_timer.IsEnabled)
        {
            _timer.Start();
        }
        else if (!enabled && _timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void SetStatus(string status)
    {
        Status = status;
        Changed?.Invoke();
    }
}
