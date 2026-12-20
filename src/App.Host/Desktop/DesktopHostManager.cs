using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Desktop;
using Haayaa.Native.Input;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Desktop;

/// <summary>
/// Gère les fenêtres hôtes accrochées au bureau : une par moniteur.
/// <list type="bullet">
/// <item>accroche initiale (WorkerW, deux structures de bureau) ;</item>
/// <item>surveillance : redémarrage d'explorer.exe, fenêtres détruites, écrans ajoutés/retirés, DPI ;</item>
/// <item>mode « derrière les icônes » : un widget survolé passe temporairement au-dessus des icônes
///       pour recevoir les clics et le clavier, puis redescend ;</item>
/// <item>mode édition : les hôtes couvrent tout l'écran, au-dessus des icônes.</item>
/// </list>
/// </summary>
public sealed class DesktopHostManager : IDisposable
{
    private static readonly TimeSpan LowerDelay = TimeSpan.FromMilliseconds(450);

    private readonly MessageWindow _messageWindow;
    private readonly Dictionary<string, MonitorHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _healthTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _displayDebounce;
    private readonly DesktopIconProbe _iconProbe = new();
    private DesktopLayer _layer;
    private bool _editMode;
    private bool _reattachPending;
    private string _monitorSignature = string.Empty;
    private DateTime _lowerRequestedAt = DateTime.MinValue;
    private bool _disposed;

    public DesktopHostManager(MessageWindow messageWindow, DesktopLayer layer)
    {
        _messageWindow = messageWindow;
        _layer = layer;

        _healthTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _healthTimer.Tick += (_, _) => HealthCheck();

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        _hoverTimer.Tick += (_, _) => HoverTick();

        _displayDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _displayDebounce.Tick += (_, _) =>
        {
            _displayDebounce.Stop();
            SyncMonitors();
        };

        _messageWindow.TaskbarCreated += OnTaskbarCreated;
        _messageWindow.DisplayChanged += () => _displayDebounce.Start();
        _messageWindow.SettingChanged += (wParam, area) =>
        {
            if (wParam == Win32.SPI_SETWORKAREA)
            {
                _displayDebounce.Start();
            }
        };
        _messageWindow.ResumedFromSuspend += () => ScheduleReattachCheck();
    }

    /// <summary>Accroche au bureau (fenêtres de l'Explorateur).</summary>
    public DesktopAttachment Attachment { get; } = new();

    /// <summary>Hôtes actuels (un par moniteur connecté).</summary>
    public IReadOnlyCollection<MonitorHost> Hosts => _hosts.Values;

    public IReadOnlyList<DisplayMonitor> Monitors { get; private set; } = Array.Empty<DisplayMonitor>();

    public DesktopLayer Layer => _layer;

    public bool EditMode => _editMode;

    /// <summary>Un hôte a été créé (nouvel écran, ou recréation après redémarrage de l'Explorateur).</summary>
    public event Action<MonitorHost>? HostAdded;

    /// <summary>Un hôte va être détruit (écran retiré, réaccrochage) : ses widgets doivent être libérés.</summary>
    public event Action<MonitorHost>? HostRemoving;

    /// <summary>La géométrie ou le DPI d'un moniteur a changé.</summary>
    public event Action<MonitorHost>? HostChanged;

    /// <summary>Démarre : localise le bureau, crée les hôtes et lance la surveillance.</summary>
    public bool Start()
    {
        TryEnableMixedDpiHosting();

        if (!Attachment.Refresh(TimeSpan.FromSeconds(10)))
        {
            ScheduleReattachCheck();
            _healthTimer.Start();
            return false;
        }

        SyncMonitors();
        _healthTimer.Start();
        UpdateHoverTimer();
        return true;
    }

    /// <summary>Change la couche (derrière / au-dessus des icônes).</summary>
    public void SetLayer(DesktopLayer layer)
    {
        if (_layer == layer)
        {
            return;
        }

        _layer = layer;
        Log.Info($"[bureau] couche : {layer}");
        foreach (var h in _hosts.Values)
        {
            h.ApplyPlacement(_layer, raised: false, editing: _editMode);
        }

        UpdateHoverTimer();
    }

    /// <summary>Active/désactive le mode édition (hôtes plein écran au-dessus des icônes).</summary>
    public void SetEditMode(bool enabled)
    {
        if (_editMode == enabled)
        {
            return;
        }

        _editMode = enabled;
        foreach (var h in _hosts.Values)
        {
            h.ApplyPlacement(_layer, raised: false, editing: enabled);
        }

        UpdateHoverTimer();
    }

    public MonitorHost? GetHost(string key) => _hosts.TryGetValue(key, out var h) ? h : null;

    /// <summary>Hôte du moniteur contenant le point (ou le plus proche).</summary>
    public MonitorHost? HostFromPoint(POINT p)
    {
        var m = DisplayMonitors.FromPoint(Monitors, p);
        return m is null ? null : GetHost(m.Key);
    }

    public MonitorHost? PrimaryHost =>
        _hosts.Values.FirstOrDefault(h => h.Monitor.IsPrimary) ?? _hosts.Values.FirstOrDefault();

    /// <summary>Force un réaccrochage complet (diagnostic, réglages).</summary>
    public void Reattach(string reason)
    {
        Log.Warn($"[bureau] réaccrochage complet : {reason}");
        foreach (var host in _hosts.Values.ToList())
        {
            RemoveHost(host);
        }

        if (!Attachment.Refresh(TimeSpan.FromSeconds(15)))
        {
            ScheduleReattachCheck();
            return;
        }

        _monitorSignature = string.Empty;
        SyncMonitors();
    }

    // ------------------------------------------------------------------ Moniteurs

    private void SyncMonitors()
    {
        if (_disposed || Attachment.Windows is null)
        {
            return;
        }

        var monitors = DisplayMonitors.GetAll();
        var signature = DisplayMonitors.Signature(monitors);
        Monitors = monitors;
        if (signature == _monitorSignature && _hosts.Count == monitors.Count && _hosts.Values.All(h => h.IsAlive))
        {
            return;
        }

        if (!Attachment.IsValid)
        {
            // Les fenêtres du bureau ont disparu (explorer.exe redémarre) : créer un hôte maintenant échouerait
            // (parent détruit, constaté lors d'un vrai redémarrage). Le réaccrochage complet recréera les hôtes
            // dès que le nouveau bureau sera prêt.
            ScheduleReattachCheck();
            return;
        }

        _monitorSignature = signature;
        Log.Info($"[écrans] {monitors.Count} moniteur(s) : " + string.Join(" | ", monitors));

        // Écrans retirés.
        foreach (var host in _hosts.Values.ToList())
        {
            if (!monitors.Any(m => string.Equals(m.Key, host.Key, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Info($"[écrans] écran retiré : {host.Monitor.FriendlyName} (la disposition est conservée)");
                RemoveHost(host);
            }
        }

        // Écrans ajoutés ou modifiés.
        foreach (var monitor in monitors)
        {
            if (_hosts.TryGetValue(monitor.Key, out var existing))
            {
                if (!existing.IsAlive)
                {
                    RemoveHost(existing);
                    CreateHost(monitor);
                }
                else if (!existing.Monitor.Bounds.Equals(monitor.Bounds) || existing.Monitor.Dpi != monitor.Dpi ||
                         !existing.Monitor.WorkArea.Equals(monitor.WorkArea))
                {
                    Log.Info($"[écrans] écran modifié : {monitor}");
                    existing.UpdateMonitor(monitor);
                    HostChanged?.Invoke(existing);
                }
            }
            else
            {
                CreateHost(monitor);
            }
        }
    }

    private void CreateHost(DisplayMonitor monitor)
    {
        try
        {
            var host = new MonitorHost(monitor, Attachment, _layer);
            host.Lost += OnHostLost;
            _hosts[monitor.Key] = host;
            if (_editMode)
            {
                host.ApplyPlacement(_layer, false, true);
            }

            HostAdded?.Invoke(host);
        }
        catch (Exception ex)
        {
            Log.Error($"[hôte] impossible de créer l'hôte pour {monitor}", ex);
        }
    }

    private void RemoveHost(MonitorHost host)
    {
        try
        {
            HostRemoving?.Invoke(host);
        }
        catch (Exception ex)
        {
            Log.Error("[hôte] erreur pendant la libération des widgets", ex);
        }

        host.Lost -= OnHostLost;
        _hosts.Remove(host.Key);
        host.Dispose();
    }

    // ------------------------------------------------------------------ Surveillance

    private void OnTaskbarCreated()
    {
        // Ce message est aussi envoyé lors d'un changement de DPI : on vérifie si l'Explorateur a réellement changé.
        var progman = User32.FindWindow("Progman", null);
        User32.GetWindowThreadProcessId(progman, out var pid);
        var w = Attachment.Windows;
        if (w is null || progman != w.Progman || pid != w.ExplorerProcessId || !w.IsValid)
        {
            Log.Warn($"[bureau] TaskbarCreated : nouvel Explorateur (PID {pid}), réaccrochage");
            ScheduleReattachCheck();
        }
        else
        {
            _displayDebounce.Start();
        }
    }

    private void OnHostLost(MonitorHost host)
    {
        ScheduleReattachCheck();
    }

    private void ScheduleReattachCheck()
    {
        if (_reattachPending || _disposed)
        {
            return;
        }

        _reattachPending = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _reattachPending = false;
            if (_disposed)
            {
                return;
            }

            if (!Attachment.IsValid || _hosts.Values.Any(h => !h.IsAlive) || _hosts.Count == 0)
            {
                Reattach("bureau invalide ou fenêtres hôtes perdues");
            }
        };
        timer.Start();
    }

    private void HealthCheck()
    {
        if (_disposed || _reattachPending)
        {
            return;
        }

        if (!Attachment.IsValid)
        {
            Log.Warn("[bureau] les fenêtres du bureau ont changé (explorer.exe redémarré ?)");
            ScheduleReattachCheck();
            return;
        }

        if (_hosts.Values.Any(h => !h.IsAlive))
        {
            ScheduleReattachCheck();
            return;
        }

        // Écrans : contrôle léger (signature) au cas où un message aurait été manqué.
        var signature = DisplayMonitors.Signature(DisplayMonitors.GetAll());
        if (signature != _monitorSignature)
        {
            _displayDebounce.Start();
        }

        // Parent / rang / position : l'Explorateur peut réordonner ses fenêtres (changement de fond d'écran…).
        foreach (var h in _hosts.Values)
        {
            if (h.EnsurePlacement())
            {
                Log.Debug($"[bureau] placement corrigé pour {h.Monitor.DeviceName}");
            }
        }
    }

    // ------------------------------------------------------------------ Survol (mode derrière les icônes)

    private void UpdateHoverTimer()
    {
        var needed = _layer == DesktopLayer.BehindIcons && !_editMode;
        if (needed && !_hoverTimer.IsEnabled)
        {
            _hoverTimer.Start();
        }
        else if (!needed && _hoverTimer.IsEnabled)
        {
            _hoverTimer.Stop();
            foreach (var h in _hosts.Values.Where(h => h.IsRaised))
            {
                h.ApplyPlacement(_layer, raised: false, editing: _editMode);
            }
        }
    }

    /// <summary>
    /// En mode « derrière les icônes », les icônes reçoivent les clics. Quand le curseur survole un widget
    /// (et pas une icône), on passe l'hôte au-dessus des icônes pour que le widget reçoive directement
    /// souris et clavier ; il redescend quand le curseur s'en va et que le widget n'a plus le focus.
    /// </summary>
    private void HoverTick()
    {
        if (_disposed || _editMode || _layer != DesktopLayer.BehindIcons || !InputState.TryGetCursorPos(out var pt))
        {
            return;
        }

        var desktop = Attachment.Windows;
        if (desktop is null)
        {
            return;
        }

        var buttonDown = InputState.IsAnyMouseButtonDown();
        var focus = InputState.GetForegroundFocus();

        foreach (var host in _hosts.Values)
        {
            if (!host.IsAlive)
            {
                continue;
            }

            var widget = host.HitTest(pt);
            if (host.IsRaised)
            {
                var overIcon = widget is not null && _iconProbe.IsOverIcon(desktop, pt);
                var keep = (widget is not null && !overIcon) || buttonDown || host.HasFocusWithin(focus);
                if (keep)
                {
                    _lowerRequestedAt = DateTime.MinValue;
                }
                else if (_lowerRequestedAt == DateTime.MinValue)
                {
                    _lowerRequestedAt = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - _lowerRequestedAt >= LowerDelay || overIcon)
                {
                    _lowerRequestedAt = DateTime.MinValue;
                    host.ApplyPlacement(_layer, raised: false, editing: false);
                }
            }
            else if (widget is not null && !buttonDown)
            {
                // Seulement si c'est bien le bureau qui est visible sous le curseur (pas une fenêtre d'application).
                var root = InputState.RootWindowAt(pt);
                if (desktop.IsDesktopRoot(root) && !_iconProbe.IsOverIcon(desktop, pt))
                {
                    host.ApplyPlacement(_layer, raised: true, editing: false);
                    _lowerRequestedAt = DateTime.MinValue;
                }
            }
        }
    }

    private static void TryEnableMixedDpiHosting()
    {
        try
        {
            // Autorise l'accrochage de nos fenêtres sous des fenêtres d'un autre contexte DPI (celles de l'Explorateur).
            User32.SetThreadDpiHostingBehavior(Win32.DPI_HOSTING_BEHAVIOR_MIXED);
        }
        catch (EntryPointNotFoundException)
        {
            // Windows 10 antérieur à 1803.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _healthTimer.Stop();
        _hoverTimer.Stop();
        _displayDebounce.Stop();
        foreach (var host in _hosts.Values.ToList())
        {
            RemoveHost(host);
        }

        _iconProbe.Dispose();
    }
}
