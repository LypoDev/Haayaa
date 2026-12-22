using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Host.Launcher;
using Haayaa.Host.UI;
using Haayaa.Native.Input;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;
using Haayaa.Native.Shell;
using Haayaa.Native.Taskbar;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Dock;

/// <summary>
/// Pilote le dock : création et destruction selon les réglages, placement sur l'écran principal (en pixels physiques),
/// réservation de l'espace à l'écran (barre d'application Windows), masquage automatique, retrait devant les
/// applications en plein écran et remplacement éventuel de la barre des tâches de Windows.
/// </summary>
public sealed class DockController : IDockActions, IDisposable
{
    private readonly AppHost _app;
    private readonly SettingsStore _settings;
    private readonly MessageWindow _messages;
    private readonly string _pinsDir;
    private readonly DispatcherTimer _layoutTimer;
    private readonly DispatcherTimer _stateTimer;
    private readonly DispatcherTimer _autoHideTimer;
    private Snapshot? _applied;
    private DockWindow? _window;
    private DockModel? _model;
    private IconLoader? _icons;
    private AppBar? _appBar;
    private string? _reservationKey;
    private TaskbarReplacement? _replacement;
    private NotificationAreaHost? _tray;
    private StartKeyHook? _startKey;
    private DisplayMonitor? _monitor;
    private RECT _edgeArea;
    private bool _fullscreen;
    private bool _maximizedInFront;
    private DateTime _maximizedPendingSince = DateTime.MaxValue;
    private bool _autoHideActive;
    private bool _forceReserve;
    private DateTime _outsideSince = DateTime.MaxValue;
    private DateTime _revealUntil = DateTime.MinValue;

    public DockController(AppHost app, SettingsStore settings, MessageWindow messages, string pinsDir)
    {
        _app = app;
        _settings = settings;
        _messages = messages;
        _pinsDir = pinsDir;

        _layoutTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _layoutTimer.Tick += (_, _) =>
        {
            _layoutTimer.Stop();
            UpdateLayout();
        };

        // Applications en plein écran (le dock s'efface devant elles).
        _stateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _stateTimer.Tick += (_, _) =>
        {
            CheckFullscreen();
            _startKey?.ReportUiAlive(); // le crochet de la touche Windows sait que l'interface répond
        };

        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(90) };
        _autoHideTimer.Tick += (_, _) => AutoHideTick();

        _messages.DisplayChanged += OnDisplayChanged;
        _messages.TaskbarCreated += OnTaskbarCreated;
        _messages.SettingChanged += OnSystemSettingChanged;
        _messages.SessionEnding += OnSessionEnding;
        _messages.MessageReceived += OnMessage;
        _settings.Changed += OnSettingsChanged;

        // L'application a pu s'arrêter brutalement en laissant la barre des tâches masquée : on la rétablit
        // d'abord (état d'origine), elle sera de nouveau masquée ci-dessous si l'option est active.
        TaskbarReplacement.RecoverIfNeeded(TaskbarReplacement.StateFile);
        Apply(_settings.Current.Dock);
    }

    /// <summary>Vrai si le dock est affiché.</summary>
    public bool IsActive => _window is not null;

    /// <summary>Fenêtre du dock (null s'il est désactivé).</summary>
    public DockWindow? Window => _window;

    // ------------------------------------------------------------------ Réglages

    private void OnSettingsChanged(AppSettings s) => Apply(s.Dock);

    private void Apply(DockSettings d)
    {
        if (d.Enabled && d.Pins is null)
        {
            // Premier lancement du dock : reprise des épingles de la barre des tâches (l'appel est rejoué par Update).
            var pins = DockApps.ImportTaskbarPins(_pinsDir);
            if (pins.Count == 0)
            {
                pins = DockApps.DefaultPins();
            }

            Log.Info($"[dock] {pins.Count} épingle(s) importée(s)");
            _settings.Update(s => s.Dock.Pins = pins);
            return;
        }

        var snap = Snapshot.From(d);
        if (snap == _applied)
        {
            return;
        }

        var previous = _applied;
        _applied = snap;

        if (!d.Enabled)
        {
            if (_window is not null)
            {
                TearDown();
                Log.Info("[dock] désactivé");
            }

            _replacement?.Disable();
            return;
        }

        var created = false;
        if (_window is null)
        {
            Create();
            created = true;
        }

        if (created || previous?.PinsKey != snap.PinsKey)
        {
            _model!.SetPins(d.Pins ?? new List<DockPin>());
        }

        _model!.ShowRunningApps = d.ShowRunningApps;
        UpdateStatusSources(d);
        UpdateStartKey(d);

        if (created || previous is null || previous.Position != snap.Position || previous.IconSize != snap.IconSize ||
            previous.Magnify != snap.Magnify || previous.ShowClock != snap.ShowClock || WantAutoHide(d) != _autoHideActive)
        {
            _window!.Configure(d.Position, d.IconSize, d.Magnify, d.ShowClock);
            ApplyAutoHide(created ? 1.5 : 0.8);
        }

        if (d.ReplaceTaskbar)
        {
            _replacement ??= new TaskbarReplacement(TaskbarReplacement.StateFile, _messages);
            _replacement.Enable();
        }
        else
        {
            _replacement?.Disable();
        }
    }

    private void Create()
    {
        _icons = new IconLoader();
        _model = new DockModel(_messages, _icons);
        _model.LaunchFailed += (name, error) =>
            _app.Tray?.ShowNotification($"Impossible d'ouvrir {name}", error);
        _window = new DockWindow(_model, this);
        _window.OwnTrayMenuFactory = () => _app.Tray?.MenuFactory?.Invoke();
        _window.LayoutChanged += ScheduleLayout;
        _window.WindowMessage += OnWindowMessage;
        _window.DpiChanged += (_, _) => ScheduleLayout();
        WindowPositioning.EnsureHandle(_window);
        _model.DockHandle = new WindowInteropHelper(_window).Handle;
        _appBar = new AppBar(_model.DockHandle);
        _model.Refresh();
        _window.Show();
        _stateTimer.Start();
        Log.Info($"[dock] activé ({_model.Items.Count} élément(s), {_model.WindowCount} fenêtre(s) ouverte(s), crochet shell : {(_model.HookRegistered ? "oui" : "non")})");
    }

    /// <summary>Zone d'état du dock : réseau, son et batterie, et icônes des applications en arrière-plan.</summary>
    private void UpdateStatusSources(DockSettings d)
    {
        if (_window is null)
        {
            return;
        }

        // Icônes des applications seulement quand le dock remplace la barre des tâches (sinon elles y restent).
        var wantTray = d.ShowTrayIcons && d.ReplaceTaskbar;
        if (wantTray && _tray is null)
        {
            var host = new NotificationAreaHost();
            if (host.Start())
            {
                _tray = host;

                // Notre propre icône : même processus, donc non concernée par l'invitation envoyée aux applications.
                _app.Tray?.Reannounce();
            }
            else
            {
                host.Dispose();
                Log.Warn("[dock] zone de notification indisponible : icônes des applications non affichées");
            }
        }
        else if (!wantTray)
        {
            StopTray();
        }

        _window.SetStatusSources(d.ShowSystemIcons, _tray);
    }

    /// <summary>Touche Windows et Ctrl+Échap : ouvrent le lanceur (crochet clavier), selon les réglages.</summary>
    private void UpdateStartKey(DockSettings d)
    {
        var want = d.UseLauncher && d.WinKeyOpensLauncher && _app.Launcher is not null;
        if (want && _startKey is null)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var hook = new StartKeyHook();
            hook.StartRequested += () => dispatcher.BeginInvoke(OnStartKey);
            if (hook.Start())
            {
                _startKey = hook;
            }
            else
            {
                hook.Dispose();
            }
        }
        else if (!want)
        {
            StopStartKey();
        }
    }

    private void OnStartKey()
    {
        if (_window is not null && _settings.Current.Dock is { Enabled: true, UseLauncher: true, WinKeyOpensLauncher: true } &&
            _app.Launcher is { } launcher)
        {
            Log.Debug("[dock] touche Windows : lanceur");
            launcher.Toggle();
        }
    }

    private void StopStartKey()
    {
        _startKey?.Dispose();
        _startKey = null;
    }

    private void StopTray()
    {
        if (_tray is null)
        {
            return;
        }

        _window?.SetStatusSources(_settings.Current.Dock is { Enabled: true, ShowSystemIcons: true }, null);
        _tray.Dispose();
        _tray = null;
        _app.Tray?.Reannounce();
    }

    private void TearDown()
    {
        StopTray();
        StopStartKey();
        _layoutTimer.Stop();
        _stateTimer.Stop();
        _autoHideTimer.Stop();
        _appBar?.Dispose();
        _appBar = null;
        _reservationKey = null;
        _window?.Close();
        _window = null;
        _model?.Dispose();
        _model = null;
        _icons?.Dispose();
        _icons = null;
        _fullscreen = false;
        _maximizedInFront = false;
        _maximizedPendingSince = DateTime.MaxValue;
        _autoHideActive = false;
    }

    // ------------------------------------------------------------------ Placement

    private void ScheduleLayout()
    {
        if (_window is not null && !_layoutTimer.IsEnabled)
        {
            _layoutTimer.Start();
        }
    }

    /// <summary>Calcule la taille du dock, réserve l'espace si nécessaire et place la fenêtre (pixels physiques).</summary>
    private void UpdateLayout()
    {
        if (_window is null || _model is null)
        {
            return;
        }

        var monitors = DisplayMonitors.GetAll();
        var mon = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        if (mon is null)
        {
            return;
        }

        _monitor = mon;
        var d = _settings.Current.Dock;
        var s = mon.Scale;
        var edge = d.Position;
        var horizontal = edge == DockPosition.Bottom;
        var reserve = !_autoHideActive && _appBar is not null;

        // Icônes nettes même agrandies.
        var zoom = horizontal && d.Magnify ? DockWindow.MaxZoom : 1.0;
        _model.IconPixels = (int)Math.Ceiling(d.IconSize * s * zoom / 16.0) * 16;

        var wa = mon.WorkArea;
        var bounds = mon.Bounds;

        // Zone de travail sans notre propre réservation (sinon le dock se pousserait lui-même).
        if (_appBar is { IsRegistered: true } && _reservationKey is not null)
        {
            var r = _appBar.Reserved;
            switch (edge)
            {
                case DockPosition.Bottom when r.Bottom >= wa.Bottom:
                    wa = new RECT(wa.Left, wa.Top, wa.Right, Math.Max(wa.Bottom, r.Bottom));
                    break;
                case DockPosition.Left when r.Left <= wa.Left:
                    wa = new RECT(Math.Min(wa.Left, r.Left), wa.Top, wa.Right, wa.Bottom);
                    break;
                case DockPosition.Right when r.Right >= wa.Right:
                    wa = new RECT(wa.Left, wa.Top, Math.Max(wa.Right, r.Right), wa.Bottom);
                    break;
            }
        }

        var lengthPx = horizontal ? bounds.Width : wa.Height;
        var size = _window.ComputeWindowSize(lengthPx / s - (horizontal ? 32 : 0));
        var w = (int)Math.Round(size.Width * s);
        var h = horizontal ? (int)Math.Round(size.Height * s) : wa.Height;

        RECT area;
        if (reserve)
        {
            var thickness = (int)Math.Ceiling(_window.ReservedThickness * s);
            var abe = edge switch
            {
                DockPosition.Left => Shell32.ABE_LEFT,
                DockPosition.Right => Shell32.ABE_RIGHT,
                _ => Shell32.ABE_BOTTOM,
            };

            // Barres latérales : hauteur de la zone de travail (pour ne pas chevaucher une barre des tâches en bas).
            var proposal = horizontal ? bounds : new RECT(bounds.Left, wa.Top, bounds.Right, wa.Bottom);
            var key = $"{abe}|{proposal}|{thickness}";
            if (_forceReserve || key != _reservationKey || !_appBar!.IsRegistered)
            {
                _appBar!.Reserve(abe, proposal, thickness);
                _reservationKey = key;
                Log.Info($"[dock] espace réservé ({edge}, {thickness} px) : {_appBar.Reserved}");
            }

            area = _appBar!.Reserved;
            if (!horizontal)
            {
                h = area.Height;
            }
        }
        else
        {
            if (_appBar is { IsRegistered: true })
            {
                _appBar.Remove();
                _reservationKey = null;
                Log.Info("[dock] réservation d'espace libérée (masquage automatique)");
            }

            area = wa;
        }

        _forceReserve = false;
        _edgeArea = area;

        int x, y;
        switch (edge)
        {
            case DockPosition.Left:
                x = area.Left;
                y = area.Top;
                break;
            case DockPosition.Right:
                x = area.Right - w;
                y = area.Top;
                break;
            default:
                x = bounds.Left + (bounds.Width - w) / 2;
                y = area.Bottom - h;
                break;
        }

        var current = WindowPositioning.GetPhysicalRect(_window);
        if (current.Left != x || current.Top != y || current.Width != w || current.Height != h)
        {
            WindowPositioning.SetPhysicalBounds(_window, x, y, w, h);
            Log.Debug($"[dock] fenêtre {x},{y} {w}×{h} (icônes {_window.EffectiveIconSize:0} DIP, écran {mon.FriendlyName})");
        }

        _tray?.SetBounds(new RECT(x, y, x + w, y + h));
    }

    private void OnDisplayChanged()
    {
        _forceReserve = true;
        ScheduleLayout();
    }

    private void OnTaskbarCreated()
    {
        // Explorateur redémarré : il a oublié les barres d'application, on réserve de nouveau l'espace.
        if (_appBar is { IsRegistered: true })
        {
            _appBar.Remove();
            _reservationKey = null;
        }

        AppHost.After(TimeSpan.FromSeconds(1), () =>
        {
            _forceReserve = true;
            ScheduleLayout();
        });
    }

    private void OnSystemSettingChanged(uint action, string? area)
    {
        // Zone de travail modifiée (barre des tâches, autre barre d'application) : on se replace.
        if (action == Win32.SPI_SETWORKAREA)
        {
            ScheduleLayout();
        }
    }

    private void OnWindowMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == AppBar.CallbackMessage && msg != 0)
        {
            switch ((uint)wParam.ToInt64())
            {
                case Shell32.ABN_STATECHANGE:
                case Shell32.ABN_POSCHANGED:
                    _forceReserve = true;
                    ScheduleLayout();
                    break;
                case Shell32.ABN_FULLSCREENAPP:
                    CheckFullscreen();
                    break;
            }

            return;
        }

        switch (msg)
        {
            case Win32.WM_ACTIVATE:
                _appBar?.NotifyActivated();
                break;
            case Win32.WM_WINDOWPOSCHANGED:
                _appBar?.NotifyWindowPosChanged();
                break;
        }
    }

    // ------------------------------------------------------------------ Plein écran et masquage automatique

    private bool WantAutoHide(DockSettings d) => d.AutoHide || (d.HideOnMaximized && _maximizedInFront);

    /// <summary>Masquage automatique (réglage, ou fenêtre agrandie au premier plan) : pas de réservation, réapparition au bord.</summary>
    private void ApplyAutoHide(double revealSeconds)
    {
        var autoHide = WantAutoHide(_settings.Current.Dock);
        _autoHideActive = autoHide;
        if (!autoHide)
        {
            _outsideSince = DateTime.MaxValue;
        }

        _forceReserve = true;
        UpdateLayout();
        if (autoHide)
        {
            _revealUntil = DateTime.UtcNow.AddSeconds(revealSeconds);
            _autoHideTimer.Start();
        }
        else
        {
            _autoHideTimer.Stop();
            _window?.SetHidden(false);
        }
    }

    private void CheckFullscreen()
    {
        if (_window is null || _monitor is null)
        {
            return;
        }

        var fg = User32.GetForegroundWindow();
        var onMonitor = fg != IntPtr.Zero &&
                        User32.MonitorFromWindow(fg, Win32.MONITOR_DEFAULTTONEAREST) == _monitor.Handle &&
                        !IsOwnWindow(fg);

        // Fenêtre agrandie au premier plan (ou l'un de ses dialogues) : masquage automatique, elle occupe alors tout
        // l'écran et le dock réapparaît au bord. Ce n'est pas un plein écran (jeu, vidéo), où le dock reste caché.
        var captioned = onMonitor &&
                        ((long)User32.GetWindowLongPtr(fg, Win32.GWL_STYLE) & Win32.WS_CAPTION) == Win32.WS_CAPTION &&
                        ((long)User32.GetWindowLongPtr(fg, Win32.GWL_EXSTYLE) & Win32.WS_EX_TOOLWINDOW) == 0;
        var owner = captioned ? User32.GetWindow(fg, Win32.GW_OWNER) : IntPtr.Zero;
        var maximized = captioned && (User32.IsZoomed(fg) || (owner != IntPtr.Zero && User32.IsZoomed(owner)));
        var fullscreen = onMonitor && !maximized && TaskbarWindows.IsFullscreen(fg);

        // Menus, Alt+Tab, panneaux du système et fenêtres de Haayaa (sans barre de titre ou hors écran) ne changent
        // rien : seuls le bureau et les fenêtres ordinaires décident.
        if (captioned || (onMonitor && User32.GetClassNameOf(fg) is "Progman" or "WorkerW"))
        {
            UpdateMaximized(maximized && _settings.Current.Dock.HideOnMaximized);
        }

        if (fullscreen == _fullscreen)
        {
            return;
        }

        _fullscreen = fullscreen;
        if (fullscreen)
        {
            _window.Hide();
            Log.Info($"[dock] application en plein écran : dock masqué ({User32.GetClassNameOf(fg)})");
        }
        else
        {
            _window.Show();
            Log.Info("[dock] fin du plein écran : dock réaffiché");
        }
    }

    /// <summary>Changement retenu s'il dure une seconde : pas de redimensionnement des fenêtres à chaque passage.</summary>
    private void UpdateMaximized(bool wanted)
    {
        if (wanted == _maximizedInFront)
        {
            _maximizedPendingSince = DateTime.MaxValue;
            return;
        }

        var now = DateTime.UtcNow;
        if (_maximizedPendingSince == DateTime.MaxValue)
        {
            _maximizedPendingSince = now;
            return;
        }

        if (now - _maximizedPendingSince < TimeSpan.FromMilliseconds(900))
        {
            return;
        }

        _maximizedPendingSince = DateTime.MaxValue;
        _maximizedInFront = wanted;
        if (WantAutoHide(_settings.Current.Dock) != _autoHideActive)
        {
            Log.Debug(wanted ? "[dock] fenêtre agrandie : masquage automatique" : "[dock] plus de fenêtre agrandie : place réservée");
            ApplyAutoHide(0);
        }
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private void AutoHideTick()
    {
        if (_window is null || _fullscreen || !User32.GetCursorPos(out var p))
        {
            return;
        }

        var win = WindowPositioning.GetPhysicalRect(_window);
        var s = _monitor?.Scale ?? 1;
        var edge = _window.Edge;

        if (_window.IsHiddenState)
        {
            // Réapparition quand le pointeur touche le bord de l'écran, au droit du dock.
            var touch = edge switch
            {
                DockPosition.Left => p.X <= _edgeArea.Left + 1 && p.X >= _edgeArea.Left - 2 && p.Y >= win.Top && p.Y < win.Bottom,
                DockPosition.Right => p.X >= _edgeArea.Right - 2 && p.X <= _edgeArea.Right + 1 && p.Y >= win.Top && p.Y < win.Bottom,
                _ => p.Y >= _edgeArea.Bottom - 2 && p.Y <= _edgeArea.Bottom + 1 && p.X >= win.Left && p.X < win.Right,
            };
            if (touch && !InputState.IsAnyMouseButtonDown())
            {
                _window.SetHidden(false);
                _outsideSince = DateTime.MaxValue;
            }

            return;
        }

        var panel = _window.PanelScreenRect;
        var margin = (int)Math.Round(14 * s);
        var inside = (p.X >= panel.Left - margin && p.X < panel.Right + margin && p.Y >= panel.Top - margin && p.Y < panel.Bottom + margin) ||
                     (_window.IsMouseOver && p.X >= win.Left && p.X < win.Right && p.Y >= win.Top && p.Y < win.Bottom);
        if (inside || _window.IsBusy || DateTime.UtcNow < _revealUntil)
        {
            _outsideSince = DateTime.MaxValue;
            return;
        }

        if (_outsideSince == DateTime.MaxValue)
        {
            _outsideSince = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - _outsideSince > TimeSpan.FromMilliseconds(650))
        {
            _window.SetHidden(true);
            _outsideSince = DateTime.MaxValue;
        }
    }

    // ------------------------------------------------------------------ Actions (IDockActions)

    public void OpenStart()
    {
        // Lanceur d'applications de Haayaa (centré sur l'écran), ou menu Démarrer de Windows si l'option est désactivée.
        if (_settings.Current.Dock.UseLauncher && _app.Launcher is { } launcher)
        {
            launcher.Toggle();
            return;
        }

        WindowsTaskbar.OpenStartMenu();
    }

    /// <summary>Vrai si une application installée (lanceur) est épinglée au dock.</summary>
    public bool IsAppPinned(InstalledApp app) => (_settings.Current.Dock.Pins ?? new List<DockPin>()).Any(p => PinMatches(p, app));

    public void PinApp(InstalledApp app)
    {
        // Applications de bureau sans identifiant propre (« Microsoft.AutoGenerated… ») : épinglées par leur programme,
        // pour que leurs fenêtres soient reconnues. Les autres par leur identifiant (raccourci et arguments conservés).
        var pin = !app.IsPackaged && app.Id.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase) &&
                  app.TargetPath is { } exe && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? new DockPin { Path = exe, Name = app.Name }
            : new DockPin { Path = DockApps.AppsFolderPrefix + app.Id, Name = app.Name };
        _settings.Update(s =>
        {
            var pins = (s.Dock.Pins ?? new List<DockPin>()).ToList();
            if (!pins.Any(p => PinMatches(p, app)))
            {
                pins.Add(pin);
            }

            s.Dock.Pins = pins;
        });
        Log.Info($"[dock] épinglé depuis le lanceur : {app.Name}");
    }

    public void UnpinApp(InstalledApp app)
    {
        _settings.Update(s => s.Dock.Pins = (s.Dock.Pins ?? new List<DockPin>()).Where(p => !PinMatches(p, app)).ToList());
        Log.Info($"[dock] désépinglé depuis le lanceur : {app.Name}");
    }

    private static bool PinMatches(DockPin pin, InstalledApp app)
    {
        if (string.Equals(pin.Path, DockApps.AppsFolderPrefix + app.Id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (app.TargetPath is null || !string.IsNullOrWhiteSpace(pin.Arguments))
        {
            return false;
        }

        var resolved = ResolvedPin.Resolve(pin);
        return string.Equals(resolved.TargetPath, app.TargetPath, StringComparison.OrdinalIgnoreCase);
    }

    public void ShowDesktop() => DockApps.ToggleDesktop();

    public void OpenClock()
    {
        // Centre de notifications et calendrier de Windows.
        if (DockApps.Launch("ms-actioncenter:") is not null)
        {
            DockApps.Launch("timedate.cpl");
        }
    }

    public void Pin(DockItem item)
    {
        var w = item.Windows.FirstOrDefault();
        if (w is null)
        {
            return;
        }

        var pin = DockApps.PinFor(w, item.Name);
        if (string.IsNullOrWhiteSpace(pin.Path))
        {
            return;
        }

        _settings.Update(s =>
        {
            var pins = (s.Dock.Pins ?? new List<DockPin>()).ToList();
            if (!pins.Any(p => SamePin(p, pin)))
            {
                pins.Add(pin);
            }

            s.Dock.Pins = pins;
        });
        Log.Info($"[dock] épinglé : {pin.Name} ({pin.Path})");
    }

    public void Unpin(DockItem item)
    {
        if (item.Pin?.Pin is not { } pin)
        {
            return;
        }

        _settings.Update(s => s.Dock.Pins = (s.Dock.Pins ?? new List<DockPin>()).Where(p => !SamePin(p, pin)).ToList());
        Log.Info($"[dock] désépinglé : {pin.Name}");

        // Raccourci copié par le dock et devenu inutile.
        if (IsInPinsDir(pin.Path) && _settings.Current.Dock.Pins?.Any(p => string.Equals(p.Path, pin.Path, StringComparison.OrdinalIgnoreCase)) != true)
        {
            try
            {
                File.Delete(pin.Path);
            }
            catch (Exception ex)
            {
                Log.Debug("[dock] suppression du raccourci : " + ex.Message);
            }
        }
    }

    public void ReorderPins(IReadOnlyList<ResolvedPin> order) =>
        _settings.Update(s => s.Dock.Pins = order.Select(p => p.Pin).ToList());

    public void PinFiles(IReadOnlyList<string> paths, int index)
    {
        var pins = (_settings.Current.Dock.Pins ?? new List<DockPin>()).ToList();
        var insert = Math.Clamp(index, 0, pins.Count);
        foreach (var path in paths)
        {
            var target = path;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".lnk" or ".url" or ".appref-ms" && !IsInPinsDir(path))
            {
                // Copie du raccourci : l'épingle reste valable si l'original est supprimé.
                try
                {
                    Directory.CreateDirectory(_pinsDir);
                    target = UniquePath(Path.Combine(_pinsDir, Path.GetFileName(path)));
                    File.Copy(path, target);
                }
                catch (Exception ex)
                {
                    Log.Warn("[dock] copie du raccourci impossible : " + ex.Message);
                    target = path;
                }
            }

            var name = ext == ".exe" ? DockApps.DescribeFile(path) : Path.GetFileNameWithoutExtension(path);
            var pin = new DockPin { Path = target, Name = name };
            if (pins.Any(p => SamePin(p, pin) || string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            pins.Insert(insert++, pin);
            Log.Info($"[dock] épinglé par glisser-déposer : {name}");
        }

        _settings.Update(s => s.Dock.Pins = pins);
    }

    public void AddDockMenuItems(ContextMenu menu)
    {
        var d = _settings.Current.Dock;
        DockWindow.AddItem(menu, "Gestionnaire des tâches", "\uE9D9", () => DockApps.Launch("taskmgr.exe"));
        DockWindow.AddItem(menu, "Paramètres rapides (réseau, son…)", "\uE9E9", () => DockApps.Launch("ms-actioncenter:controlcenter/&showFooter=true"));
        DockWindow.AddItem(menu, "Paramètres de Windows", "\uE713", () => DockApps.Launch("ms-settings:"));
        menu.Items.Add(new Separator());

        var position = new MenuItem { Header = "Position", Icon = new TextBlock { Text = "\uE7C4" } };
        DockWindow.AddItem(position, "En bas (flottant)", "\uE74B", () => _settings.Update(s => s.Dock.Position = DockPosition.Bottom), d.Position == DockPosition.Bottom);
        DockWindow.AddItem(position, "Barre latérale gauche", "\uE76B", () => _settings.Update(s => s.Dock.Position = DockPosition.Left), d.Position == DockPosition.Left);
        DockWindow.AddItem(position, "Barre latérale droite", "\uE76C", () => _settings.Update(s => s.Dock.Position = DockPosition.Right), d.Position == DockPosition.Right);
        menu.Items.Add(position);
        DockWindow.AddItem(menu, "Masquer automatiquement", "\uE8A9", () => _settings.Update(s => s.Dock.AutoHide = !s.Dock.AutoHide), d.AutoHide);
        if (d.Position == DockPosition.Bottom)
        {
            DockWindow.AddItem(menu, "Effet de loupe", "\uE71E", () => _settings.Update(s => s.Dock.Magnify = !s.Dock.Magnify), d.Magnify);
        }

        DockWindow.AddItem(menu, "Applications ouvertes", "\uE737", () => _settings.Update(s => s.Dock.ShowRunningApps = !s.Dock.ShowRunningApps), d.ShowRunningApps);
        DockWindow.AddItem(menu, "Remplacer la barre des tâches", "\uE7EF", () => _settings.Update(s => s.Dock.ReplaceTaskbar = !s.Dock.ReplaceTaskbar), d.ReplaceTaskbar);
        menu.Items.Add(new Separator());
        DockWindow.AddItem(menu, "Ajouter un widget…", "\uE710", _app.ShowAddPanel);
        DockWindow.AddItem(menu, "Mode édition des widgets", "\uE70F", () => _app.EditMode?.Toggle());
        DockWindow.AddItem(menu, "Réglages du dock…", "\uE713", () => _app.ShowSettings("Dock"));
        DockWindow.AddItem(menu, "Désactiver le dock", "\uE8BB", () => _settings.Update(s => s.Dock.Enabled = false));
        DockWindow.AddItem(menu, $"Quitter {AppInfo.DisplayName}", "\uE7E8", () => Application.Current.Shutdown(0));
    }

    // ------------------------------------------------------------------ Divers

    /// <summary>Message envoyé par « Haayaa --restore-taskbar » à l'instance en cours.</summary>
    private bool OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != TaskbarReplacement.RestoreMessage || msg == 0)
        {
            return false;
        }

        Log.Info("[dock] restauration de la barre des tâches demandée (--restore-taskbar)");
        _replacement?.Disable();
        _settings.Update(s => s.Dock.ReplaceTaskbar = false);
        return true;
    }

    private void OnSessionEnding()
    {
        // Fermeture de session : la barre des tâches retrouve son état d'origine (le masquage automatique est un réglage système).
        if (_replacement?.IsActive == true)
        {
            _replacement.Disable();
            AppHost.After(TimeSpan.FromSeconds(20), () =>
            {
                // Fermeture annulée : on reprend.
                if (_settings.Current.Dock is { Enabled: true, ReplaceTaskbar: true })
                {
                    _replacement?.Enable();
                }
            });
        }
    }

    /// <summary>Enregistre une image du dock (diagnostic, --capture-dock).</summary>
    public void CaptureTo(string path)
    {
        if (_window is null)
        {
            Log.Warn("[dock] capture impossible : dock désactivé");
            return;
        }

        var bmp = _window.RenderSnapshot();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        var items = _model?.Items.Where(i => i.Kind == DockItemKind.App)
            .Select(i => $"{i.Name}{(i.IsPinned ? "*" : string.Empty)}{(i.IsRunning ? $"[{i.WindowCount}]" : string.Empty)}{(i.IsActive ? "!" : string.Empty)}{(i.Icon is null ? "?" : string.Empty)}");
        Log.Info($"[dock] capture {path} : fenêtre={WindowPositioning.GetPhysicalRect(_window)} réservé={(_appBar is { IsRegistered: true } ? _appBar.Reserved.ToString() : "non")} " +
                 $"masqué={_window.IsHiddenState} éléments={string.Join(", ", items ?? Enumerable.Empty<string>())}");
        _window.CaptureFlyouts(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path)));
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _messages.DisplayChanged -= OnDisplayChanged;
        _messages.TaskbarCreated -= OnTaskbarCreated;
        _messages.SettingChanged -= OnSystemSettingChanged;
        _messages.SessionEnding -= OnSessionEnding;
        _messages.MessageReceived -= OnMessage;
        TearDown();
        _replacement?.Dispose();
        _replacement = null;
    }

    private bool IsInPinsDir(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(_pinsDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool SamePin(DockPin a, DockPin b) =>
        string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Arguments ?? string.Empty, b.Arguments ?? string.Empty, StringComparison.Ordinal);

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Réglages du dock appliqués (pour ne réagir qu'aux changements utiles).</summary>
    private sealed record Snapshot(bool Enabled, DockPosition Position, bool AutoHide, bool ReplaceTaskbar, int IconSize,
        bool Magnify, bool ShowClock, bool ShowRunningApps, bool UseLauncher, bool ShowSystemIcons, bool ShowTrayIcons, string PinsKey)
    {
        public static Snapshot From(DockSettings d) => new(d.Enabled, d.Position, d.AutoHide, d.ReplaceTaskbar, d.IconSize,
            d.Magnify, d.ShowClock, d.ShowRunningApps, d.UseLauncher, d.ShowSystemIcons, d.ShowTrayIcons,
            string.Join("\n", (d.Pins ?? new List<DockPin>()).Select(p => $"{p.Path}|{p.Arguments}|{p.Name}")));
    }
}
