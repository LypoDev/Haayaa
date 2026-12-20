using System.Diagnostics;
using System.Globalization;
using System.Windows;
using Haayaa.Core;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Layout;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;
using Microsoft.Web.WebView2.Core;

namespace Haayaa.Host.Widgets;

public enum WidgetHostState
{
    Created,
    Loading,
    Ready,
    Failed,
    Disposed,
}

/// <summary>
/// Hôte d'une instance de widget : une fenêtre enfant de l'hôte du moniteur, contenant SON PROPRE contrôle
/// WebView2 (profil de données isolé, fond transparent, échelle DPI du moniteur).
/// Il relaie les messages <c>window.app</c> vers le <see cref="BridgeRouter"/>.
/// </summary>
public sealed class WidgetHost : IBridgeContext, IDisposable
{
    private readonly WidgetHostServices _services;
    private CoreWebView2Controller? _controller;
    private CoreWebView2Environment? _environment;
    private int _generation;
    private bool _disposed;
    private readonly List<DateTime> _crashes = new();

    public WidgetHost(WidgetHostServices services, WidgetPackage package, WidgetPlacement placement, MonitorHost monitor)
    {
        _services = services;
        Package = package;
        Placement = placement;
        Monitor = monitor;

        var r = ClientRect;
        Window = new HostWindow(monitor.Window.Handle, r.Left, r.Top, r.Width, r.Height, $"Haayaa.Widget {package.Id}");
        Window.Resized += (_, _) => UpdateControllerBounds();
        Window.FocusReceived += () =>
        {
            try
            {
                _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
            }
            catch (Exception ex)
            {
                Log.Debug("MoveFocus : " + ex.Message);
            }
        };
        monitor.AddWidget(this);
    }

    public WidgetPackage Package { get; private set; }

    public WidgetPlacement Placement { get; }

    public MonitorHost Monitor { get; private set; }

    public HostWindow Window { get; }

    public string InstanceId => Placement.InstanceId;

    public string WidgetId => Package.Id;

    public WidgetHostState State { get; private set; } = WidgetHostState.Created;

    public string? LastError { get; private set; }

    /// <summary>Le widget tourne dans l'environnement « réseau » (permission network accordée).</summary>
    public bool NetworkEnabled { get; private set; }

    public bool IsVisible => !_disposed;

    public CoreWebView2? CoreWebView2 => _controller?.CoreWebView2;

    /// <summary>La page du widget a fini de charger.</summary>
    public event Action<WidgetHost>? Loaded;

    /// <summary>La page est déchargée (rechargement, recréation, fermeture) : ses abonnements doivent être libérés.</summary>
    public event Action<WidgetHost>? Unloading;

    /// <summary>Rectangle en pixels physiques, relatif à l'hôte du moniteur.</summary>
    public RECT ClientRect
    {
        get
        {
            var s = Monitor.Scale;
            return RECT.FromXYWH(
                (int)Math.Round(Placement.X * s),
                (int)Math.Round(Placement.Y * s),
                Math.Max(1, (int)Math.Round(Placement.Width * s)),
                Math.Max(1, (int)Math.Round(Placement.Height * s)));
        }
    }

    /// <summary>Rectangle en coordonnées écran (pixels physiques).</summary>
    public RECT ScreenRect => ClientRect.Offset(Monitor.Monitor.Bounds.Left, Monitor.Monitor.Bounds.Top);

    /// <summary>Permission demandée par le manifest ET accordée par l'utilisateur.</summary>
    public bool HasPermission(string permission) =>
        Package.Manifest.Requests(permission) && _services.IsPermissionGranted(WidgetId, permission);

    /// <summary>Permissions effectives (demandées et accordées).</summary>
    public IReadOnlyList<string> EffectivePermissions => Package.Manifest.Permissions.Where(HasPermission).ToList();

    /// <summary>Nom du profil WebView2 (dossier de données isolé) d'une instance.</summary>
    public static string ProfileNameFor(string instanceId) => "w-" + instanceId;

    /// <summary>Crée le contrôle WebView2 et charge la page du widget.</summary>
    public async Task StartAsync()
    {
        if (_disposed)
        {
            return;
        }

        var generation = ++_generation;
        State = WidgetHostState.Loading;
        NetworkEnabled = HasPermission(WidgetPermissions.Network);

        try
        {
            var env = await _services.Environments.GetAsync(NetworkEnabled);
            if (_disposed || generation != _generation || !Window.IsAlive)
            {
                return;
            }

            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = ProfileNameFor(InstanceId);
            options.IsInPrivateModeEnabled = false;
            options.ScriptLocale = CultureInfo.CurrentCulture.Name;

            var controller = await env.CreateCoreWebView2ControllerAsync(Window.Handle, options);
            if (_disposed || generation != _generation || !Window.IsAlive)
            {
                controller.Close();
                return;
            }

            _environment = env;
            _controller = controller;
            Configure(controller, env);
            UpdateControllerBounds();
            ApplyMemoryLevel();

            var core = controller.CoreWebView2;
            _services.Resources.Attach(this, core, env, NetworkEnabled);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(_services.Runtime.Build(_services.BuildState(this)));
            if (_disposed || generation != _generation)
            {
                return;
            }

            core.Navigate($"{AppInfo.WidgetOrigin}/{Package.Manifest.Entry}");
            Log.Info($"[widget] {WidgetId}/{InstanceId} : chargement ({(NetworkEnabled ? "réseau" : "hors ligne")}, " +
                     $"échelle {Monitor.Scale:0.##}, {ClientRect.Width}x{ClientRect.Height} px)");
        }
        catch (Exception ex)
        {
            State = WidgetHostState.Failed;
            LastError = ex.Message;
            Log.Error($"[widget] {WidgetId}/{InstanceId} : échec de création du WebView2", ex);
        }
    }

    private void Configure(CoreWebView2Controller controller, CoreWebView2Environment env)
    {
        // Fond transparent : les zones non dessinées par la page laissent voir le fond d'écran.
        controller.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        // L'échelle est gérée par nous, par moniteur (le parent appartient à l'Explorateur, qui couvre tous les écrans).
        controller.ShouldDetectMonitorScaleChanges = false;
        controller.RasterizationScale = Monitor.Scale;
        controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
        controller.IsVisible = true;

        var core = controller.CoreWebView2;
        var devTools = _services.DevToolsEnabled();
        var s = core.Settings;
        s.AreDevToolsEnabled = devTools;
        s.AreDefaultContextMenusEnabled = true;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsBuiltInErrorPageEnabled = true;
        s.AreBrowserAcceleratorKeysEnabled = devTools;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsReputationCheckingRequired = false;

        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        core.ScriptDialogOpening += (_, e) => Log.Info($"[widget] {WidgetId} : boîte de dialogue JS ignorée ({e.Kind}) : {e.Message}");
        core.ProcessFailed += OnProcessFailed;
        core.WebMessageReceived += OnWebMessageReceived;
        core.ContextMenuRequested += (_, e) => _services.ContextMenu?.Invoke(this, e, env);
    }

    /// <summary>Active ou non les outils de développement (réglage « mode développeur »), sans recharger la page.</summary>
    /// <summary>
    /// Économie de mémoire : WebView2 réduit ses caches et rend de la mémoire au système. Le widget reste affiché et
    /// actif ; seul un redessin peut être un peu plus lent.
    /// </summary>
    public void ApplyMemoryLevel()
    {
        try
        {
            if (_controller?.CoreWebView2 is { } core)
            {
                core.MemoryUsageTargetLevel = _services.MemorySaver()
                    ? CoreWebView2MemoryUsageTargetLevel.Low
                    : CoreWebView2MemoryUsageTargetLevel.Normal;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[widget] niveau mémoire : " + ex.Message);
        }
    }

    public void ApplyDevTools(bool enabled)
    {
        try
        {
            if (_controller?.CoreWebView2 is { } core)
            {
                core.Settings.AreDevToolsEnabled = enabled;
                core.Settings.AreBrowserAcceleratorKeysEnabled = enabled;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("DevTools : " + ex.Message);
        }
    }

    /// <summary>Applique le schéma de couleurs (prefers-color-scheme) au profil du widget.</summary>
    public void ApplyColorScheme(bool dark)
    {
        try
        {
            if (_controller?.CoreWebView2 is { } core)
            {
                core.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("PreferredColorScheme : " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ Événements WebView2

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.Uri.StartsWith(AppInfo.WidgetOrigin + "/", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            Log.Info($"[widget] {WidgetId} : navigation hors du widget bloquée → {e.Uri}");
            return;
        }

        // Nouvelle page (premier chargement ou rechargement) : l'ancienne perd ses abonnements.
        Unloading?.Invoke(this);
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;
        var allowed = uri.StartsWith(AppInfo.WidgetOrigin + "/", StringComparison.OrdinalIgnoreCase) ||
                      uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase);
        if (!allowed)
        {
            e.Cancel = true;
            Log.Info($"[widget] {WidgetId} : cadre (iframe) bloqué → {uri}");
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.IsSuccess)
        {
            State = WidgetHostState.Ready;
            LastError = null;
            PushState();
            Loaded?.Invoke(this);
        }
        else
        {
            State = WidgetHostState.Failed;
            LastError = $"Navigation : {e.WebErrorStatus}";
            Log.Warn($"[widget] {WidgetId} : échec de chargement ({e.WebErrorStatus}, HTTP {e.HttpStatusCode})");
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true; // jamais de nouvelle fenêtre WebView2
        if (e.IsUserInitiated && NetworkEnabled &&
            Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            // Un lien ouvert volontairement par l'utilisateur (widget connecté) s'ouvre dans le navigateur par défaut.
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn("Ouverture du lien impossible", ex);
            }
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Warn($"[widget] {WidgetId}/{InstanceId} : processus en échec ({e.ProcessFailedKind}, {e.Reason})");
        if (_disposed)
        {
            return;
        }

        _crashes.Add(DateTime.UtcNow);
        _crashes.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(2));
        if (_crashes.Count > 3)
        {
            State = WidgetHostState.Failed;
            LastError = "Le widget a planté plusieurs fois ; rechargez-le manuellement.";
            Log.Error($"[widget] {WidgetId} : trop de plantages, rechargement automatique abandonné");
            return;
        }

        var delay = TimeSpan.FromSeconds(1.5 * _crashes.Count);
        _ = Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(delay);
            if (_disposed)
            {
                return;
            }

            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                await RecreateAsync();
            }
            else
            {
                Reload();
            }
        });
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || !e.Source.StartsWith(AppInfo.WidgetOrigin + "/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string json;
        try
        {
            json = e.WebMessageAsJson;
        }
        catch (Exception)
        {
            return;
        }

        if (json.Length > 2_000_000)
        {
            Log.Warn($"[api] {WidgetId} : message trop volumineux ignoré ({json.Length} octets)");
            return;
        }

        var response = await _services.Router.HandleAsync(this, json);
        if (response is not null)
        {
            PostJson(response);
        }
    }

    // ------------------------------------------------------------------ Communication

    /// <summary>Envoie un événement <c>{ event, data }</c> au widget.</summary>
    public void PostEvent(string name, object? data) => PostJson(BridgeRouter.EventMessage(name, data));

    /// <summary>Envoie un message déjà sérialisé (diffusion du même événement à plusieurs widgets).</summary>
    public void PostMessageJson(string json)
    {
        if (State is WidgetHostState.Ready or WidgetHostState.Loading)
        {
            PostJson(json);
        }
    }

    /// <summary>Envoie la position et la taille courantes (léger, pendant un déplacement).</summary>
    public void PushGeometry()
    {
        PostEvent("host.geometry", new
        {
            x = Placement.X,
            y = Placement.Y,
            width = Placement.Width,
            height = Placement.Height,
        });
    }

    /// <summary>Envoie l'état courant (thème, fond, mode édition, position…) au widget.</summary>
    public void PushState()
    {
        if (State is WidgetHostState.Ready or WidgetHostState.Loading)
        {
            PostEvent("host.state", _services.BuildState(this));
        }
    }

    private void PostJson(string json)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => PostJson(json));
            return;
        }

        try
        {
            _controller?.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            Log.Debug($"[api] envoi impossible à {WidgetId} : {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ Géométrie

    /// <summary>Repositionne la fenêtre d'après <see cref="Placement"/> (DIP) et l'échelle du moniteur.</summary>
    public void ApplyBounds()
    {
        if (_disposed)
        {
            return;
        }

        var r = ClientRect;
        Window.SetBounds(r.Left, r.Top, r.Width, r.Height);
        UpdateControllerBounds();
        Monitor.UpdateRegion();
        try
        {
            _controller?.NotifyParentWindowPositionChanged();
        }
        catch (Exception)
        {
            // Sans importance.
        }
    }

    /// <summary>Le moniteur a changé (résolution, DPI).</summary>
    public void OnMonitorChanged(bool dpiChanged)
    {
        if (dpiChanged && _controller is not null)
        {
            _controller.RasterizationScale = Monitor.Scale;
        }

        ApplyBounds();
        PushState();
    }

    /// <summary>Déplace le widget vers l'hôte d'un autre moniteur.</summary>
    public void MoveToMonitor(MonitorHost target)
    {
        if (ReferenceEquals(target, Monitor) || _disposed)
        {
            return;
        }

        Monitor.RemoveWidget(this);
        Window.Reparent(target.Window.Handle);
        Monitor = target;
        target.AddWidget(this);
        if (_controller is not null)
        {
            _controller.RasterizationScale = target.Scale;
        }

        ApplyBounds();
    }

    private void UpdateControllerBounds()
    {
        if (_controller is null || !Window.IsAlive)
        {
            return;
        }

        var (w, h) = Window.GetClientSize();
        try
        {
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, Math.Max(1, w), Math.Max(1, h));
        }
        catch (Exception ex)
        {
            Log.Debug("Bounds : " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ Cycle de vie

    public void Reload()
    {
        try
        {
            if (_controller?.CoreWebView2 is { } core)
            {
                core.Reload();
            }
            else
            {
                _ = RecreateAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[widget] {WidgetId} : rechargement impossible", ex);
        }
    }

    /// <summary>Recrée complètement le WebView2 (changement de permissions, environnement perdu…).</summary>
    public async Task RecreateAsync(WidgetPackage? newPackage = null)
    {
        if (_disposed)
        {
            return;
        }

        if (newPackage is not null)
        {
            Package = newPackage;
        }

        CloseController();
        await StartAsync();
    }

    public void OpenDevTools()
    {
        try
        {
            _controller?.CoreWebView2?.OpenDevToolsWindow();
        }
        catch (Exception ex)
        {
            Log.Warn("Outils de développement indisponibles", ex);
        }
    }

    private void CloseController()
    {
        _generation++;
        if (_controller is not null)
        {
            Unloading?.Invoke(this);
        }

        var controller = _controller;
        _controller = null;
        _environment = null;
        if (controller is not null)
        {
            try
            {
                controller.Close();
            }
            catch (Exception)
            {
                // Le contrôleur peut déjà être invalide (fenêtre parente détruite).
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
        State = WidgetHostState.Disposed;
        CloseController();
        Monitor.RemoveWidget(this);
        Window.Destroy();
    }
}
