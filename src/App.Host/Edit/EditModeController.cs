using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Input;
using Haayaa.Core.Layout;
using Haayaa.Core.Settings;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Services;
using Haayaa.Host.Widgets;
using Haayaa.Native.Input;
using Haayaa.Native.Interop;

namespace Haayaa.Host.Edit;

/// <summary>
/// Mode édition : les hôtes passent au-dessus des icônes et couvrent tout l'écran, chaque widget affiche
/// un cadre (déplacer, redimensionner, supprimer) et une surface montre la grille magnétique.
/// Le déplacement est suivi nativement (position du curseur), ce qui permet de passer d'un écran à l'autre,
/// avec aimantation sur la grille (Alt pour la désactiver) et Échap pour annuler.
/// </summary>
public sealed class EditModeController : IEditActions, IDisposable
{
    private const int DragThreshold = 3;

    private readonly DesktopHostManager _desktop;
    private readonly WidgetManager _widgets;
    private readonly WidgetCatalog _catalog;
    private readonly SettingsStore _settings;
    private readonly ThemeService _theme;
    private readonly WebViewEnvironmentProvider _environments;
    private readonly string _runtimeDir;
    private readonly Dictionary<MonitorHost, EditSurface> _surfaces = new();
    private readonly DispatcherTimer _dragTimer;
    private readonly DispatcherTimer _keyTimer;
    private readonly uint _processId = (uint)Environment.ProcessId;
    private DragSession? _drag;
    private bool _escapeWasDown;
    private bool _disposed;

    public EditModeController(DesktopHostManager desktop, WidgetManager widgets, WidgetCatalog catalog, SettingsStore settings,
        ThemeService theme, WebViewEnvironmentProvider environments, string runtimeDir)
    {
        _desktop = desktop;
        _widgets = widgets;
        _catalog = catalog;
        _settings = settings;
        _theme = theme;
        _environments = environments;
        _runtimeDir = runtimeDir;

        _dragTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        _dragTimer.Tick += (_, _) => DragTick();
        _keyTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
        _keyTimer.Tick += (_, _) => KeyTick();

        _desktop.HostAdded += OnHostAdded;
        _desktop.HostRemoving += RemoveSurface;
        _desktop.HostChanged += OnHostChanged;
        _settings.Changed += _ => RefreshSurfaces();
        _theme.Changed += RefreshSurfaces;
        _widgets.InstancesChanged += KeepSurfacesAtBottom;
    }

    public bool IsActive { get; private set; }

    /// <summary>Raccourci affiché dans les indications (mis à jour par l'application).</summary>
    public string HotKeyText { get; set; } = "Ctrl+Alt+E";

    /// <summary>Le mode édition a été activé (true) ou quitté (false).</summary>
    public event Action<bool>? ActiveChanged;

    /// <summary>Un widget a été retiré en mode édition (pour proposer l'annulation).</summary>
    public event Action<string>? WidgetRemoved;

    public void Toggle()
    {
        if (IsActive)
        {
            Exit();
        }
        else
        {
            Enter();
        }
    }

    public void Enter()
    {
        if (IsActive || _disposed)
        {
            return;
        }

        IsActive = true;
        Log.Info("[édition] mode édition activé");
        _desktop.SetEditMode(true);
        foreach (var host in _desktop.Hosts)
        {
            CreateSurface(host);
        }

        _widgets.PushStateAll();
        _escapeWasDown = InputState.IsEscapeDown();
        _keyTimer.Start();
        ActiveChanged?.Invoke(true);
    }

    public void Exit()
    {
        if (!IsActive)
        {
            return;
        }

        FinishDrag(commit: true);
        IsActive = false;
        _keyTimer.Stop();
        foreach (var surface in _surfaces.Values)
        {
            surface.Dispose();
        }

        _surfaces.Clear();
        _desktop.SetEditMode(false);
        _widgets.PushStateAll();
        _widgets.FlushLayout();
        Log.Info("[édition] mode édition terminé, disposition enregistrée");
        ActiveChanged?.Invoke(false);
    }

    // ------------------------------------------------------------------ Actions demandées par les widgets (cadre d'édition)

    public void BeginInteraction(WidgetHost widget, string mode)
    {
        if (!IsActive || _drag is not null || !InputState.TryGetCursorPos(out var pt) || !InputState.IsLeftButtonDown())
        {
            return;
        }

        StartDrag(widget, mode == "resize" && widget.Package.Manifest.Resizable, pt);
    }

    public void RequestRemove(WidgetHost widget)
    {
        if (!IsActive)
        {
            return;
        }

        var name = widget.Package.Manifest.Name;
        var host = widget.Monitor;
        if (_widgets.RemoveWidget(widget.InstanceId))
        {
            if (_surfaces.TryGetValue(host, out var surface))
            {
                surface.Toast($"« {name} » retiré — « Annuler » dans la barre d'édition pour le rétablir");
            }

            WidgetRemoved?.Invoke(name);
        }
    }

    /// <summary>Ajoute un widget à la première place libre de l'écran principal (ou de l'écran indiqué).</summary>
    public WidgetHost? AddWidget(string widgetId, MonitorHost? host = null)
    {
        var widget = _widgets.AddWidget(widgetId, host ?? _desktop.PrimaryHost);
        if (widget is not null)
        {
            Highlight(widget);
        }

        return widget;
    }

    /// <summary>
    /// Ajoute un widget sous le curseur et commence immédiatement son déplacement
    /// (glisser-déposer depuis le panneau « Ajouter un widget »).
    /// </summary>
    public WidgetHost? AddAtCursorAndDrag(string widgetId)
    {
        if (!InputState.TryGetCursorPos(out var pt) || _catalog.Find(widgetId) is not { } package)
        {
            return null;
        }

        if (!IsActive)
        {
            Enter();
        }

        var host = _desktop.HostFromPoint(pt) ?? _desktop.PrimaryHost;
        if (host is null)
        {
            return null;
        }

        var size = package.Manifest.DefaultSize;
        var b = host.Monitor.Bounds;
        var grabX = Math.Min(size.Width / 2, 120);
        var preferred = new RectD((pt.X - b.Left) / host.Scale - grabX, (pt.Y - b.Top) / host.Scale - 24, size.Width, size.Height);
        var widget = _widgets.AddWidget(widgetId, host, preferred, exact: true);
        if (widget is not null && InputState.IsLeftButtonDown())
        {
            StartDrag(widget, resize: false, pt);
        }

        return widget;
    }

    /// <summary>Signale brièvement un widget qui vient d'être ajouté (cible affichée sur la surface).</summary>
    private void Highlight(WidgetHost widget)
    {
        if (_surfaces.TryGetValue(widget.Monitor, out var surface))
        {
            surface.ShowTarget(widget.Placement.Rect);
            AppHost.After(TimeSpan.FromMilliseconds(900), () =>
            {
                if (_drag is null)
                {
                    surface.ShowTarget(null);
                }
            });
        }
    }

    // ------------------------------------------------------------------ Déplacement / redimensionnement

    private sealed class DragSession
    {
        public required WidgetHost Widget { get; init; }

        public required bool Resize { get; init; }

        public required POINT StartCursor { get; init; }

        public required RectD StartRect { get; init; }

        public required MonitorHost StartHost { get; init; }

        /// <summary>Déplacement : point saisi, en DIP relatifs au coin supérieur gauche du widget.</summary>
        public required (double X, double Y) Grab { get; init; }

        /// <summary>Redimensionnement : écart entre le curseur et le coin inférieur droit (DIP).</summary>
        public required (double X, double Y) CornerOffset { get; init; }

        public bool Moved { get; set; }

        public MonitorHost? TargetShownOn { get; set; }
    }

    private void StartDrag(WidgetHost widget, bool resize, POINT pt)
    {
        var host = widget.Monitor;
        var scale = host.Scale;
        var b = host.Monitor.Bounds;
        var rect = widget.Placement.Rect;
        var cursorX = (pt.X - b.Left) / scale;
        var cursorY = (pt.Y - b.Top) / scale;
        _drag = new DragSession
        {
            Widget = widget,
            Resize = resize,
            StartCursor = pt,
            StartRect = rect,
            StartHost = host,
            Grab = (cursorX - rect.X, cursorY - rect.Y),
            CornerOffset = (rect.Right - cursorX, rect.Bottom - cursorY),
        };
        _widgets.BringToFront(widget);
        KeepSurfacesAtBottom();
        _dragTimer.Start();
    }

    private void DragTick()
    {
        var d = _drag;
        if (d is null)
        {
            _dragTimer.Stop();
            return;
        }

        if (!IsActive || d.Widget.State == WidgetHostState.Disposed)
        {
            FinishDrag(commit: false);
            return;
        }

        if (InputState.IsEscapeDown())
        {
            CancelDrag();
            return;
        }

        if (!InputState.TryGetCursorPos(out var pt))
        {
            return;
        }

        var released = !InputState.IsLeftButtonDown();
        if (!d.Moved)
        {
            if (Math.Abs(pt.X - d.StartCursor.X) < DragThreshold && Math.Abs(pt.Y - d.StartCursor.Y) < DragThreshold)
            {
                if (released)
                {
                    FinishDrag(commit: false);
                }

                return;
            }

            d.Moved = true;
        }

        var edit = _settings.Current.Edit;
        var snap = edit.SnapToGrid && !InputState.IsAltDown();
        var grid = Math.Clamp(edit.GridSize, 4, 128);
        var (free, target) = d.Resize ? ComputeResize(d, pt, snap, grid) : ComputeMove(d, pt, snap, grid);

        if (released)
        {
            Apply(d.Widget, target);
            FinishDrag(commit: true);
            return;
        }

        Apply(d.Widget, free);
        ShowTarget(d, snap ? target : null);
    }

    private (RectD Free, RectD Target) ComputeMove(DragSession d, POINT pt, bool snap, double grid)
    {
        var host = _desktop.HostFromPoint(pt) ?? d.Widget.Monitor;
        if (!ReferenceEquals(host, d.Widget.Monitor) && host.IsAlive)
        {
            // Passage sur un autre écran : le widget change d'hôte (et d'échelle DPI).
            ShowTarget(d, null);
            d.Widget.MoveToMonitor(host);
            KeepSurfacesAtBottom();
        }

        host = d.Widget.Monitor;
        var scale = host.Scale;
        var b = host.Monitor.Bounds;
        var w = d.Widget.Placement.Width;
        var h = d.Widget.Placement.Height;
        var area = WidgetManager.WorkAreaDip(host);
        var free = LayoutGeometry.ClampToArea(new RectD((pt.X - b.Left) / scale - d.Grab.X, (pt.Y - b.Top) / scale - d.Grab.Y, w, h), area);
        var target = snap
            ? LayoutGeometry.ClampToArea(new RectD(LayoutGeometry.Snap(free.X, grid), LayoutGeometry.Snap(free.Y, grid), w, h), area)
            : free;
        return (free, target);
    }

    private (RectD Free, RectD Target) ComputeResize(DragSession d, POINT pt, bool snap, double grid)
    {
        var host = d.Widget.Monitor;
        var scale = host.Scale;
        var b = host.Monitor.Bounds;
        var m = d.Widget.Package.Manifest;
        var min = m.EffectiveMinSize;
        var max = m.EffectiveMaxSize;
        var area = WidgetManager.WorkAreaDip(host);
        var x = d.Widget.Placement.X;
        var y = d.Widget.Placement.Y;
        var maxW = Math.Max(min.Width, Math.Min(max.Width, area.Right - x));
        var maxH = Math.Max(min.Height, Math.Min(max.Height, area.Bottom - y));

        var right = (pt.X - b.Left) / scale + d.CornerOffset.X;
        var bottom = (pt.Y - b.Top) / scale + d.CornerOffset.Y;
        var w = Math.Clamp(right - x, min.Width, maxW);
        var h = Math.Clamp(bottom - y, min.Height, maxH);
        var free = new RectD(x, y, w, h);
        if (!snap)
        {
            return (free, free);
        }

        var sw = Math.Clamp(LayoutGeometry.Snap(x + w, grid) - x, min.Width, maxW);
        var sh = Math.Clamp(LayoutGeometry.Snap(y + h, grid) - y, min.Height, maxH);
        return (free, new RectD(x, y, sw, sh));
    }

    private static void Apply(WidgetHost widget, RectD r)
    {
        var p = widget.Placement;
        if (Math.Abs(p.X - r.X) < 0.01 && Math.Abs(p.Y - r.Y) < 0.01 &&
            Math.Abs(p.Width - r.Width) < 0.01 && Math.Abs(p.Height - r.Height) < 0.01)
        {
            return;
        }

        p.X = Math.Round(r.X, 2);
        p.Y = Math.Round(r.Y, 2);
        p.Width = Math.Round(r.Width, 2);
        p.Height = Math.Round(r.Height, 2);
        widget.ApplyBounds();
        widget.PushGeometry();
    }

    private void ShowTarget(DragSession d, RectD? rect)
    {
        var host = d.Widget.Monitor;
        if (d.TargetShownOn is { } previous && !ReferenceEquals(previous, host) && _surfaces.TryGetValue(previous, out var old))
        {
            old.ShowTarget(null);
        }

        if (_surfaces.TryGetValue(host, out var surface))
        {
            surface.ShowTarget(rect);
            d.TargetShownOn = rect is null ? null : host;
        }
    }

    private void CancelDrag()
    {
        var d = _drag;
        if (d is null)
        {
            return;
        }

        if (d.Moved)
        {
            if (!ReferenceEquals(d.Widget.Monitor, d.StartHost) && d.StartHost.IsAlive)
            {
                d.Widget.MoveToMonitor(d.StartHost);
            }

            Apply(d.Widget, d.StartRect);
        }

        Log.Debug("[édition] déplacement annulé (Échap)");
        FinishDrag(commit: false);
    }

    private void FinishDrag(bool commit)
    {
        var d = _drag;
        _drag = null;
        _dragTimer.Stop();
        if (d is null)
        {
            return;
        }

        ShowTarget(d, null);
        if (d.Widget.State == WidgetHostState.Disposed)
        {
            return;
        }

        if (d.Moved)
        {
            d.Widget.PushState();
            if (commit)
            {
                _widgets.CommitPlacement(d.Widget);
                Log.Info($"[édition] {d.Widget.WidgetId} {(d.Resize ? "redimensionné" : "déplacé")} : {d.Widget.Placement.Rect} sur {d.Widget.Monitor.Monitor.FriendlyName}");
            }
        }

        // Le bouton Échap qui a annulé le déplacement ne doit pas aussi quitter le mode édition.
        _escapeWasDown = InputState.IsEscapeDown();
    }

    // ------------------------------------------------------------------ Clavier

    /// <summary>Échap quitte le mode édition quand le bureau (ou une fenêtre de l'application) est au premier plan.</summary>
    private void KeyTick()
    {
        if (_drag is not null)
        {
            return;
        }

        var down = InputState.IsEscapeDown();
        if (down && !_escapeWasDown && IsDesktopOrOwnWindow(User32.GetForegroundWindow()))
        {
            Exit();
        }

        _escapeWasDown = down;
    }

    private bool IsDesktopOrOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return true;
        }

        if (_desktop.Attachment.Windows is { } desktop && desktop.IsDesktopRoot(hwnd))
        {
            return true;
        }

        User32.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == _processId;
    }

    // ------------------------------------------------------------------ Surfaces

    private void OnHostAdded(MonitorHost host)
    {
        if (IsActive)
        {
            CreateSurface(host);
        }
    }

    private void OnHostChanged(MonitorHost host)
    {
        if (_surfaces.TryGetValue(host, out var surface))
        {
            surface.UpdateMonitor();
            surface.SetState(BuildSurfaceState(host));
        }
    }

    private void CreateSurface(MonitorHost host)
    {
        if (_surfaces.ContainsKey(host) || !host.IsAlive)
        {
            return;
        }

        var surface = new EditSurface(host, _environments, _runtimeDir, BuildSurfaceState(host));
        surface.Command += OnSurfaceCommand;
        _surfaces[host] = surface;
        _ = surface.StartAsync();
    }

    private void RemoveSurface(MonitorHost host)
    {
        if (_drag is not null && ReferenceEquals(_drag.Widget.Monitor, host))
        {
            FinishDrag(commit: false);
        }

        if (_surfaces.Remove(host, out var surface))
        {
            surface.Dispose();
        }
    }

    private void RefreshSurfaces()
    {
        foreach (var (host, surface) in _surfaces)
        {
            surface.SetState(BuildSurfaceState(host));
        }
    }

    private void KeepSurfacesAtBottom()
    {
        foreach (var surface in _surfaces.Values)
        {
            surface.SendToBottom();
        }
    }

    private void OnSurfaceCommand(EditSurface surface, string command, JsonElement args)
    {
        switch (command)
        {
            case "exit":
                Exit();
                break;
            case "ready":
                surface.SetState(BuildSurfaceState(surface.Host));
                break;
        }
    }

    private JsonObject BuildSurfaceState(MonitorHost host)
    {
        var edit = _settings.Current.Edit;
        var area = WidgetManager.WorkAreaDip(host);
        var accent = _theme.GetAccent(wallpaperAccess: true);
        return new JsonObject
        {
            ["theme"] = new JsonObject
            {
                ["mode"] = _theme.IsDark ? "dark" : "light",
                ["accent"] = accent.ToHex(),
                ["radius"] = _settings.Current.Appearance.CornerRadius,
            },
            ["grid"] = edit.GridSize,
            ["snap"] = edit.SnapToGrid,
            ["showGrid"] = edit.ShowGrid,
            ["hotkey"] = HotKeyText,
            ["showHint"] = ReferenceEquals(host, _desktop.PrimaryHost) || _desktop.Hosts.Count == 1,
            ["workArea"] = new JsonObject
            {
                ["x"] = Math.Round(area.X, 2),
                ["y"] = Math.Round(area.Y, 2),
                ["width"] = Math.Round(area.Width, 2),
                ["height"] = Math.Round(area.Height, 2),
            },
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dragTimer.Stop();
        _keyTimer.Stop();
        foreach (var surface in _surfaces.Values)
        {
            surface.Dispose();
        }

        _surfaces.Clear();
        _desktop.HostAdded -= OnHostAdded;
        _desktop.HostRemoving -= RemoveSurface;
        _desktop.HostChanged -= OnHostChanged;
        _widgets.InstancesChanged -= KeepSurfacesAtBottom;
    }
}
