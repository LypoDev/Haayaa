using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Hue;
using Haayaa.Core.Input;
using Haayaa.Core.Layout;
using Haayaa.Core.Permissions;
using Haayaa.Core.Settings;
using Haayaa.Core.Storage;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Dock;
using Haayaa.Host.Diagnostics;
using Haayaa.Host.Edit;
using Haayaa.Host.Launcher;
using Haayaa.Host.Services;
using Haayaa.Host.UI;
using Haayaa.Host.Widgets;
using Haayaa.Native.Capture;
using Haayaa.Native.Desktop;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;
using Haayaa.SystemInfo;

namespace Haayaa.Host;

/// <summary>
/// Racine de composition de l'application : crée et relie les services (réglages, disposition, permissions,
/// collecte système, thème, notifications), accroche les hôtes au bureau, y place les widgets et gère
/// l'interface (zone de notification, mode édition, réglages).
/// </summary>
public sealed class AppHost : IDisposable
{
    /// <summary>Identifiant du raccourci global du mode édition.</summary>
    public const int EditHotKeyId = 1;

    private readonly CommandLineOptions _options;
    private readonly List<WidgetHost> _diagnosticWidgets = new();
    private readonly List<IDisposable> _disposables = new();
    private WidgetPackage? _testClock;
    private EditToolbar? _toolbar;
    private AddWidgetPanel? _addPanel;
    private SettingsWindow? _settingsWindow;
    private WelcomeWindow? _welcomeWindow;
    private AppSettings? _lastSettings;
    private bool _hotKeySuspended;
    private bool _disposed;

    public AppHost(CommandLineOptions options, AppPaths paths)
    {
        _options = options;
        Paths = paths;
    }

    public AppPaths Paths { get; }

    public CommandLineOptions Options => _options;

    public SettingsStore Settings { get; private set; } = null!;

    public LayoutStore Layout { get; private set; } = null!;

    public PermissionService Permissions { get; private set; } = null!;

    public WidgetCatalog Catalog { get; private set; } = null!;

    public WidgetInstaller Installer { get; private set; } = null!;

    public WidgetStorageService Storage { get; private set; } = null!;

    public SystemMonitor SystemMonitor { get; private set; } = null!;

    public MediaSessionMonitor Media { get; private set; } = null!;

    public MessageWindow MessageWindow { get; private set; } = null!;

    public TrayIcon Tray { get; private set; } = null!;

    public NotificationService Notifications { get; private set; } = null!;

    /// <summary>Mises à jour de la version installée.</summary>
    public UpdateService Updates { get; private set; } = null!;

    /// <summary>Agendas iCalendar (fichiers importés, abonnements) lus par le widget Calendrier.</summary>
    public CalendarService Calendars { get; private set; } = null!;

    /// <summary>Pont Philips Hue et application Hue Sync, pour le widget Philips Hue.</summary>
    public HueController Hue { get; private set; } = null!;

    public WallpaperService Wallpaper { get; private set; } = null!;

    public ThemeService Theme { get; private set; } = null!;

    public DesktopHostManager Desktop { get; private set; } = null!;

    public WidgetManager Widgets { get; private set; } = null!;

    public HotKeyService HotKeys { get; private set; } = null!;

    public WidgetActions Actions { get; private set; } = null!;

    /// <summary>Widgets à télécharger.</summary>
    public GalleryService Gallery { get; private set; } = null!;

    public EditModeController? EditMode { get; private set; }

    public BridgeRouter? Router { get; private set; }

    public BridgeApi? Api { get; private set; }

    public WidgetHostServices? WidgetServices { get; private set; }

    /// <summary>Dock / barre des tâches de remplacement.</summary>
    public DockController? Dock { get; private set; }

    /// <summary>Lanceur d'applications (bouton Démarrer du dock).</summary>
    public LauncherService? Launcher { get; private set; }

    /// <summary>
    /// Démarre l'application. Renvoie un code de sortie si l'application doit s'arrêter immédiatement
    /// (modes de diagnostic), sinon null.
    /// </summary>
    public async Task<int?> StartAsync()
    {
        MessageWindow = Track(new MessageWindow());

        if (_options.DumpDesktop)
        {
            return DumpDesktop();
        }

        // ---- Données
        Settings = Track(SettingsStore.Load(Paths.SettingsFile));
        Layout = Track(LayoutStore.Load(Paths.LayoutFile));
        Storage = Track(new WidgetStorageService(Paths.StorageDir));
        Permissions = new PermissionService(Settings);
        Catalog = new WidgetCatalog(Paths.BuiltInWidgetsDir, Paths.UserWidgetsDir);
        if (_options.WidgetTests)
        {
            Catalog.AddBuiltInDirectory(Path.Combine(Paths.InstallDir, "gallery")); // présents dans une version de développement seulement
        }

        Catalog.Reload();
        Installer = new WidgetInstaller(Catalog, Paths.UserWidgetsDir, Paths.CacheDir);
        Log.MinimumLevel = Settings.Current.General.DeveloperMode ? LogLevel.Debug : LogLevel.Info;
        _lastSettings = Clone(Settings.Current);

        var runtime = WebViewEnvironmentProvider.GetRuntimeVersion();
        if (runtime is null)
        {
            Log.Error("Runtime WebView2 introuvable");
            MessageBox.Show(
                "Le composant Microsoft Edge WebView2 Runtime est nécessaire pour afficher les widgets.\n\n" +
                "Installez-le depuis https://developer.microsoft.com/microsoft-edge/webview2/ puis relancez l'application.",
                AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 2;
        }

        Log.Info($"WebView2 Runtime {runtime}");
        WidgetManager.CleanupOrphanData(Layout, Storage, Paths.WebViewDataDir);

        // ---- Services système
        SystemMonitor = Track(new SystemMonitor());
        Media = Track(new MediaSessionMonitor());
        Tray = Track(new TrayIcon(MessageWindow, Path.Combine(Paths.InstallDir, "Assets", "app.ico")));
        Notifications = Track(new NotificationService(Tray));
        Updates = Track(new UpdateService(Settings, Tray));
        Calendars = Track(new CalendarService(Settings, Paths));
        Hue = Track(CreateHue());

        // ---- Bureau, thème
        Desktop = Track(new DesktopHostManager(MessageWindow, ToDesktopLayer(Settings.Current.General.Layer)));
        Wallpaper = Track(new WallpaperService(MessageWindow, () => Desktop.Monitors));
        Theme = Track(new ThemeService(Settings, Wallpaper, MessageWindow));
        UiTheme.Apply(Theme.IsDark, Theme.GetAccent(wallpaperAccess: true));
        Theme.Changed += () => UiTheme.Apply(Theme.IsDark, Theme.GetAccent(wallpaperAccess: true));

        // ---- Widgets
        var hub = new SubscriptionHub();
        Widgets = Track(new WidgetManager(Desktop, Catalog, Layout, Permissions, Settings, Storage, Theme, Wallpaper, hub));
        Router = new BridgeRouter();
        var resources = new WidgetResourceServer(Paths.RuntimeDir) { BackdropProvider = Wallpaper.GetBackdropJpeg };
        WidgetServices = new WidgetHostServices
        {
            Environments = new WebViewEnvironmentProvider(Paths.WebViewDataDir),
            Resources = resources,
            Runtime = new RuntimeScript(Paths.RuntimeDir),
            Router = Router,
            IsPermissionGranted = Permissions.IsGranted,
            BuildState = Widgets.BuildState,
            DevToolsEnabled = () => Settings.Current.General.DeveloperMode,
            MemorySaver = () => Settings.Current.General.WidgetMemorySaver,
        };
        Api = Track(new BridgeApi(Router, hub, SystemMonitor, Media, Calendars, Hue, Storage, Theme, Notifications, Permissions, Widgets.BuildState));
        Api.Register();
        Api.OpenCalendarSettings = () => ShowSettings("Calendars");
        Api.OpenHueSync = _options.WidgetTests ? null : HueSyncApp.Open;
        Actions = new WidgetActions(Catalog, Installer, Permissions, Widgets);
        Actions.Uninstalled += OnWidgetUninstalled;
        Gallery = Track(new GalleryService(new WidgetGallery(GalleryAddress()), Catalog, Actions, Settings, Path.Combine(Paths.CacheDir, "gallery")));
        HotKeys = Track(new HotKeyService(MessageWindow));

        if (_options.RenderUiDir is { } renderDir)
        {
            // Rendu des fenêtres en PNG : services créés, mais rien n'est accroché au bureau.
            await UiSnapshots.SeedAsync(this);
            UiSnapshots.RenderAll(this, renderDir);
            return 0;
        }

        // ---- Accroche au bureau
        if (!Desktop.Start())
        {
            Log.Warn("[bureau] accrochage différé : nouvelle tentative automatique");
        }

        Wallpaper.Start();

        if (_options.SelfTest)
        {
            return await RunSelfTestAsync();
        }

        if (_options.WidgetTests)
        {
            return await RunWidgetTestsAsync();
        }

        if (_options.TestClock)
        {
            _testClock = WidgetPackage.Load(Path.Combine(Paths.RuntimeDir, "diagnostics", "test-clock"), isBuiltIn: true);
            Desktop.HostAdded += AddTestClock;
            foreach (var host in Desktop.Hosts)
            {
                AddTestClock(host);
            }
        }
        else
        {
            if (Layout.IsNew)
            {
                DefaultLayout.Apply(this);
            }

            Widgets.Attach(WidgetServices);
            _ = Calendars.StartAsync();
        }

        // ---- Mode édition, raccourci, interface
        EditMode = Track(new EditModeController(Desktop, Widgets, Catalog, Settings, Theme, WidgetServices.Environments, Paths.RuntimeDir));
        Api.Edit = EditMode;
        EditMode.ActiveChanged += OnEditModeChanged;
        EditMode.WidgetRemoved += _ => UpdateToolbar();
        Widgets.InstancesChanged += UpdateToolbar;
        RegisterEditHotKey(notifyOnFailure: true);
        Settings.Changed += OnSettingsChanged;
        MessageWindow.ActivationRequested += () => ShowSettings();
        MessageWindow.QuitRequested += () =>
        {
            Log.Info("Fermeture demandée par le programme de désinstallation");
            Application.Current.Shutdown(0);
        };
        MessageWindow.SessionEnding += () =>
        {
            Widgets.FlushLayout();
            Settings.SaveNow();
        };

        Tray.MenuFactory = BuildTrayMenu;
        Tray.LeftClicked += () => ShowSettings();
        Tray.Show();
        Tray.SetTooltip($"{AppInfo.DisplayName} — bureau vivant");

        // ---- Lanceur d'applications et dock
        Launcher = Track(new LauncherService(this, Paths.LauncherFile));
        Dock = Track(new DockController(this, Settings, MessageWindow, Path.Combine(Paths.RoamingDir, "dock")));

        // Liste des applications lue et fenêtre du lanceur créée en avance : il s'ouvre aussitôt complet.
        After(TimeSpan.FromSeconds(4), () =>
        {
            if (Settings.Current.Dock is { Enabled: true, UseLauncher: true })
            {
                _ = PrepareLauncherAsync();
            }
        });

        if (_options.StartInEditMode)
        {
            After(TimeSpan.FromMilliseconds(800), () => EditMode.Enter());
        }

        if (_options.OpenSettings)
        {
            ShowSettings();
        }

        Updates.Start();
        Gallery.Start();
        ScheduleDiagnostics();
        ScheduleWelcome();
        return null;
    }

    private static DesktopLayer ToDesktopLayer(WidgetLayer layer) =>
        layer == WidgetLayer.AboveIcons ? DesktopLayer.AboveIcons : DesktopLayer.BehindIcons;

    private T Track<T>(T disposable)
        where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    /// <summary>Le rendu des fenêtres et les tests ont leur propre galerie : rien n'est demandé à Internet.</summary>
    private string GalleryAddress() => _options.GalleryAddress
                                       ?? (_options.RenderUiDir is not null ? UiSnapshots.GalleryDir(this)
                                           : _options.WidgetTests ? GalleryUpdateTest.GalleryDir(this)
                                           : AppInfo.GalleryUrl);

    /// <summary>Le dernier widget qui pilotait les lumières est désinstallé : la clé du pont Hue n'a plus lieu d'être.</summary>
    private void OnWidgetUninstalled(WidgetPackage package)
    {
        if (package.Manifest.Requests(WidgetPermissions.Hue) && !Catalog.Packages.Any(p => p.Manifest.Requests(WidgetPermissions.Hue)))
        {
            Hue.Bridge.Unlink();
        }
    }

    private HueController CreateHue()
    {
        var account = new HueAccountStore(Settings);
        if (_options.WidgetTests)
        {
            account.Save(null); // pont d'un passage précédent
            return Track(new HueTestHome(account.Load, account.Save)).CreateController(); // jamais de vraies lumières
        }

        return new HueController(
            new HueSyncLink(HueSyncApp.GetPresence),
            new HueBridgeLink(new HueBridgeLinkOptions { Load = account.Load, Save = account.Save, Find = HueBridgeFinder.FindAsync }));
    }

    private static AppSettings Clone(AppSettings s) =>
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(s, Core.IO.JsonDefaults.Files), Core.IO.JsonDefaults.Files)!;

    // ------------------------------------------------------------------ Réglages

    private void OnSettingsChanged(AppSettings s)
    {
        var previous = _lastSettings;
        _lastSettings = Clone(s);
        Log.MinimumLevel = s.General.DeveloperMode ? LogLevel.Debug : LogLevel.Info;
        if (previous is null)
        {
            return;
        }

        if (previous.General.Layer != s.General.Layer)
        {
            Desktop.SetLayer(ToDesktopLayer(s.General.Layer));
        }

        if (previous.Edit.HotKey != s.Edit.HotKey)
        {
            RegisterEditHotKey(notifyOnFailure: false);
        }

        if (previous.General.DeveloperMode != s.General.DeveloperMode)
        {
            foreach (var w in Widgets.Instances)
            {
                w.ApplyDevTools(s.General.DeveloperMode);
            }
        }

        if (previous.General.WidgetMemorySaver != s.General.WidgetMemorySaver)
        {
            foreach (var w in Widgets.Instances)
            {
                w.ApplyMemoryLevel();
            }
        }

        if (previous.Edit.SnapToGrid != s.Edit.SnapToGrid || previous.Edit.GridSize != s.Edit.GridSize)
        {
            UpdateToolbar();
            Widgets.PushStateAll();
        }
    }

    /// <summary>Raccourci courant du mode édition (réglage, sinon valeur par défaut).</summary>
    public HotKeyGesture EditHotKey
    {
        get
        {
            var e = Settings.Current.Edit;
            return HotKeyGesture.TryParse(e.HotKey, out var g) ? g : HotKeyGesture.TryParse(EditSettings.DefaultHotKey, out var d) ? d : default;
        }
    }

    private void RegisterEditHotKey(bool notifyOnFailure)
    {
        var gesture = EditHotKey;
        if (EditMode is not null)
        {
            EditMode.HotKeyText = gesture.ToDisplayString();
        }

        if (_hotKeySuspended)
        {
            return;
        }

        if (!HotKeys.Register(EditHotKeyId, gesture, () => EditMode?.Toggle(), out var error) && notifyOnFailure)
        {
            Tray.ShowNotification(AppInfo.DisplayName, (error ?? "Raccourci indisponible.") +
                                                       " Choisissez-en un autre dans Réglages › Mode édition.");
        }
    }

    /// <summary>Suspend le raccourci global (pendant sa saisie dans les réglages).</summary>
    public void SuspendEditHotKey(bool suspend)
    {
        if (_hotKeySuspended == suspend || HotKeys is null)
        {
            return;
        }

        _hotKeySuspended = suspend;
        if (suspend)
        {
            HotKeys.Unregister(EditHotKeyId);
        }
        else
        {
            RegisterEditHotKey(notifyOnFailure: false);
        }
    }

    // ------------------------------------------------------------------ Mode édition : barre d'outils et panneau

    private void OnEditModeChanged(bool active)
    {
        if (active)
        {
            _toolbar ??= CreateToolbar();
            var monitor = Desktop.PrimaryHost?.Monitor ?? Desktop.Monitors.FirstOrDefault();
            if (monitor is not null)
            {
                _toolbar.ShowOn(monitor, Settings.Current.Edit.SnapToGrid, Widgets.CanUndoRemove, Widgets.LastRemovedName, EditHotKey.ToDisplayString());
            }
        }
        else
        {
            _toolbar?.Hide();
            _addPanel?.Close();
        }
    }

    private EditToolbar CreateToolbar()
    {
        var toolbar = new EditToolbar();
        toolbar.AddRequested += ShowAddPanel;
        toolbar.SnapChanged += snap => Settings.Update(s => s.Edit.SnapToGrid = snap);
        toolbar.UndoRequested += () =>
        {
            Widgets.UndoRemove();
            UpdateToolbar();
        };
        toolbar.SettingsRequested += () => ShowSettings();
        toolbar.DoneRequested += () => EditMode?.Exit();
        return toolbar;
    }

    private void UpdateToolbar()
    {
        if (_toolbar is { IsVisible: true })
        {
            _toolbar.Update(Settings.Current.Edit.SnapToGrid, Widgets.CanUndoRemove, Widgets.LastRemovedName);
        }

        if (_addPanel is { IsVisible: true })
        {
            _addPanel.SetItems(CatalogItems());
        }
    }

    /// <summary>Widgets proposés à l'ajout (hors widgets de diagnostic).</summary>
    public IEnumerable<CatalogItem> CatalogItems() => Catalog.Packages
        .Where(p => !p.Id.StartsWith("haayaa.diagnostics.", StringComparison.Ordinal))
        .Select(p => new CatalogItem(p, Widgets.CountInstances(p.Id)));

    /// <summary>Ouvre le panneau « Ajouter un widget » (active le mode édition si besoin).</summary>
    public void ShowAddPanel()
    {
        if (EditMode is null)
        {
            return;
        }

        EditMode.Enter();
        if (_addPanel is null)
        {
            _addPanel = new AddWidgetPanel(Gallery);
            if (_toolbar is not null)
            {
                _addPanel.Owner = _toolbar;
            }

            _addPanel.Closed += (_, _) => _addPanel = null;
            _addPanel.AddRequested += item =>
            {
                if (Actions.EnsurePermissions(item.Package, _addPanel))
                {
                    EditMode.AddWidget(item.Id);
                    UpdateToolbar();
                }
            };
            _addPanel.DownloadRequested += async widget =>
            {
                if (await Gallery.InstallAsync(widget, _addPanel) is { } installed && Widgets.CountInstances(installed.Id) == 0)
                {
                    EditMode.AddWidget(installed.Id);
                }

                UpdateToolbar();
            };
            _addPanel.DragOut += item =>
            {
                if (Permissions.HasDecisions(item.Id) || item.Package.IsBuiltIn || !item.Package.Manifest.Permissions.Any(WidgetPermissions.IsKnown))
                {
                    EditMode.AddAtCursorAndDrag(item.Id);
                }
                else if (Actions.EnsurePermissions(item.Package, _addPanel))
                {
                    // La boîte de dialogue a interrompu le glisser-déposer : ajout à la première place libre.
                    EditMode.AddWidget(item.Id);
                }

                UpdateToolbar();
            };
            _addPanel.InstallRequested += () =>
            {
                if (Actions.InstallInteractive(_addPanel) is { } installed)
                {
                    EditMode.AddWidget(installed.Id);
                }

                UpdateToolbar();
            };
            _addPanel.OpenFolderRequested += Actions.OpenUserWidgetsFolder;
        }

        var monitor = Desktop.PrimaryHost?.Monitor ?? Desktop.Monitors.FirstOrDefault();
        if (monitor is not null)
        {
            _addPanel.ShowOn(monitor, CatalogItems());
        }
    }

    /// <summary>Ouvre (ou ramène au premier plan) la fenêtre des réglages.</summary>
    public void ShowSettings(string? page = null)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this, page);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        else if (page is not null)
        {
            _settingsWindow.ShowPage(page);
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Activate();
    }

    /// <summary>
    /// Accueil : au premier lancement, et une fois après la mise à jour qui l'a introduit (nouveau raccourci du mode
    /// édition, vie privée). Jamais pendant les essais automatiques (--exit-after) ni avec l'horloge de test.
    /// </summary>
    private void ScheduleWelcome()
    {
        if (Settings.Current.FirstRunCompleted || _options.ExitAfterSeconds is not null || _options.TestClock)
        {
            return;
        }

        After(TimeSpan.FromSeconds(2), ShowWelcome);
    }

    /// <summary>Ouvre (ou ramène au premier plan) la fenêtre d'accueil.</summary>
    public void ShowWelcome()
    {
        if (_disposed)
        {
            return;
        }

        if (_welcomeWindow is null)
        {
            _welcomeWindow = new WelcomeWindow(this);
            _welcomeWindow.Closed += (_, _) =>
            {
                _welcomeWindow = null;
                if (!_disposed && !Settings.Current.FirstRunCompleted)
                {
                    Settings.Update(s => s.FirstRunCompleted = true);
                    Log.Info("[accueil] accueil vu");
                }
            };
            _welcomeWindow.Show();
        }

        _welcomeWindow.Activate();
    }

    // ------------------------------------------------------------------ Menu de la zone de notification

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();

        MenuItem Item(string header, string glyph, Action action, string? gesture = null, bool? isChecked = null)
        {
            var item = new MenuItem
            {
                Header = header,
                Icon = new TextBlock { Text = glyph },
                InputGestureText = gesture ?? string.Empty,
            };
            if (isChecked is not null)
            {
                item.IsCheckable = true;
                item.IsChecked = isChecked.Value;
            }

            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        Item("Mode édition", "\uE70F", () => EditMode?.Toggle(), EditHotKey.ToDisplayString(), EditMode?.IsActive ?? false);
        Item("Ajouter un widget…", "\uE710", ShowAddPanel);
        Item("Installer un widget…", "\uE896", () =>
        {
            if (Actions.InstallInteractive(null) is { } installed)
            {
                Widgets.AddWidget(installed.Id);
            }
        });
        menu.Items.Add(new Separator());
        Item("Widgets au-dessus des icônes", "\uE8A1", ToggleLayer, isChecked: Settings.Current.General.Layer == WidgetLayer.AboveIcons);
        Item("Dock", "\uE75B", () => Settings.Update(s => s.Dock.Enabled = !s.Dock.Enabled), isChecked: Settings.Current.Dock.Enabled);
        var offscreen = Widgets.GetOffscreenPlacements().Count;
        if (offscreen > 0)
        {
            Item($"Ramener les widgets d'écrans déconnectés ({offscreen})", "\uE7F4", () => Widgets.BringBackOffscreenWidgets());
        }

        Item("Recharger les widgets", "\uE72C", () => Widgets.ReloadAll());
        menu.Items.Add(new Separator());
        Item("Réglages…", "\uE713", () => ShowSettings());
        Item($"Quitter {AppInfo.DisplayName}", "\uE711", () => Application.Current.Shutdown(0));
        return menu;
    }

    private void ToggleLayer()
    {
        var layer = Settings.Current.General.Layer == WidgetLayer.AboveIcons ? WidgetLayer.BehindIcons : WidgetLayer.AboveIcons;
        Settings.Update(s => s.General.Layer = layer);
    }

    // ------------------------------------------------------------------ Diagnostic

    private void AddTestClock(MonitorHost host)
    {
        if (_testClock is null || WidgetServices is null)
        {
            return;
        }

        // Horloge de test : au centre de chaque écran (au-dessus du motif du fond d'écran, ce qui permet
        // de vérifier visuellement la transparence).
        var size = _testClock.Manifest.DefaultSize;
        var placement = new WidgetPlacement
        {
            InstanceId = "testclock-" + (Desktop.Hosts.ToList().IndexOf(host) + 1).ToString(CultureInfo.InvariantCulture),
            WidgetId = _testClock.Id,
            Width = size.Width,
            Height = size.Height,
            X = Math.Max(0, Math.Round((host.Monitor.WidthDip - size.Width) / 2)),
            Y = Math.Max(0, Math.Round((host.Monitor.HeightDip - size.Height) / 2)),
        };

        _diagnosticWidgets.RemoveAll(w => w.State == WidgetHostState.Disposed);
        var widget = new WidgetHost(WidgetServices, _testClock, placement, host);
        _diagnosticWidgets.Add(widget);
        _ = widget.StartAsync();
    }

    private async Task<int> RunWidgetTestsAsync()
    {
        var host = Desktop.PrimaryHost;
        if (host is null)
        {
            Log.Error("[tests widgets] aucun écran disponible");
            return 3;
        }

        return await new WidgetScenarioTests(this, _options.CaptureDesktopPath).RunAsync(host);
    }

    private async Task<int> RunSelfTestAsync()
    {
        var host = Desktop.PrimaryHost;
        if (host is null)
        {
            Log.Error("[autotest] aucun écran disponible");
            return 3;
        }

        var test = new SelfTest(this);
        Api!.SelfTestReport = test.OnReport;
        return await test.RunAsync(host);
    }

    private int DumpDesktop()
    {
        Log.Info(DesktopDiagnostics.DescribeTree());
        var attachment = new DesktopAttachment();
        var ok = attachment.Refresh(TimeSpan.FromSeconds(10));
        Log.Info(DesktopDiagnostics.DescribeTree());
        Log.Info("Moniteurs : " + string.Join(" | ", Native.Monitors.DisplayMonitors.GetAll()));
        return ok ? 0 : 3;
    }

    private void ScheduleDiagnostics()
    {
        if (_options.CaptureDockPath is { } dockPath)
        {
            After(TimeSpan.FromSeconds(_options.CaptureDelaySeconds), () => Dock?.CaptureTo(dockPath));
        }

        if (_options.CaptureDesktopPath is { } capturePath)
        {
            After(TimeSpan.FromSeconds(_options.CaptureDelaySeconds), () => CaptureDesktop(capturePath));
        }

        if (_options.OpenLauncherSeconds is { } openLauncher)
        {
            After(TimeSpan.FromSeconds(openLauncher), () =>
            {
                // Même chemin qu'un clic sur le bouton Démarrer du dock (deux fois : ouverture puis fermeture).
                Log.Info("[diagnostic] bouton Démarrer du dock (--open-launcher)");
                Dock?.OpenStart();
                After(TimeSpan.FromSeconds(2), () =>
                {
                    Log.Info("[diagnostic] lanceur ouvert : " + (Launcher?.Describe() ?? "aucun"));
                    Dock?.OpenStart();
                    Log.Info("[diagnostic] lanceur après second clic : " + (Launcher?.Describe() ?? "aucun"));
                });
            });
        }

        if (_options.SimulateReattachSeconds is { } reattach)
        {
            After(TimeSpan.FromSeconds(reattach), () => Desktop.Reattach("simulation (--simulate-reattach)"));
        }

        if (_options.ExitAfterSeconds is { } seconds)
        {
            After(TimeSpan.FromSeconds(seconds), () =>
            {
                Log.Info($"Arrêt automatique après {seconds} s (--exit-after)");
                Application.Current.Shutdown(0);
            });
        }
    }

    private async Task PrepareLauncherAsync()
    {
        try
        {
            await Launcher!.RefreshApps(TimeSpan.Zero);
            Launcher.Prepare();
        }
        catch (Exception ex)
        {
            Log.Error("[lanceur] préparation impossible", ex);
        }
    }

    /// <summary>Exécute une action sur le thread UI après un délai.</summary>
    public static void After(TimeSpan delay, Action action)
    {
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("Erreur dans une action différée", ex);
            }
        };
        timer.Start();
    }

    /// <summary>
    /// Capture le bureau tel que composé (même s'il est masqué par des fenêtres) : PrintWindow sur Progman.
    /// Journalise la géométrie des hôtes et des widgets.
    /// </summary>
    public void CaptureDesktop(string path)
    {
        var progman = User32.FindWindow("Progman", null);
        var image = WindowCapture.CaptureWindow(progman);
        if (image is null)
        {
            Log.Warn("[capture] PrintWindow(Progman) a échoué");
        }
        else
        {
            PngWriter.Save(image, path);
            Log.Info($"[capture] bureau (PrintWindow Progman) → {path} ({image.Width}x{image.Height})");
        }

        // Écran réel (ce que voit l'utilisateur : fenêtres comprises), un fichier par moniteur.
        var index = 0;
        foreach (var monitor in _options.CaptureScreen ? Desktop.Monitors : Array.Empty<Native.Monitors.DisplayMonitor>())
        {
            index++;
            if (WindowCapture.CaptureScreen(monitor.Bounds) is { } screen)
            {
                var screenPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", Path.GetFileNameWithoutExtension(path) + $"-screen-{index}.png");
                PngWriter.Save(screen, screenPath);
                Log.Info($"[capture] écran {monitor.DeviceName} → {screenPath}");
            }
        }

        foreach (var host in Desktop.Hosts)
        {
            User32.GetWindowRect(host.Window.Handle, out var hr);
            Log.Info($"[capture] hôte {host.Monitor.DeviceName} : rect={hr}, parent=0x{User32.GetParent(host.Window.Handle):X}, " +
                     $"visible={User32.IsWindowVisible(host.Window.Handle)}, widgets={host.Widgets.Count}");
            foreach (var w in host.Widgets)
            {
                User32.GetWindowRect(w.Window.Handle, out var wr);
                Log.Info($"[capture]   widget {w.WidgetId} : état={w.State}, rect={wr}, erreur={w.LastError ?? "-"}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _addPanel?.Close();
            _toolbar?.Close();
            _settingsWindow?.Close();
            _welcomeWindow?.Close(); // fermeture de l'application : l'accueil se réaffichera au prochain lancement
        }
        catch (Exception)
        {
            // Fermeture de l'application : sans importance.
        }

        foreach (var w in _diagnosticWidgets)
        {
            w.Dispose();
        }

        // Ordre inverse de création : interface et widgets d'abord, données en dernier (enregistrement final).
        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch (Exception ex)
            {
                Log.Error($"Erreur à la fermeture de {_disposables[i].GetType().Name}", ex);
            }
        }
    }
}
