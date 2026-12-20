using Haayaa.Core.Diagnostics;
using Haayaa.Host.Widgets;
using Haayaa.Native.Desktop;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Desktop;

/// <summary>
/// Fenêtre hôte d'un moniteur, accrochée au bureau. Elle couvre tout le moniteur mais sa région
/// est limitée aux rectangles des widgets : le reste du bureau (icônes, clics) n'est pas affecté.
/// Elle n'a pas de surface de rendu (WS_EX_NOREDIRECTIONBITMAP) : le fond d'écran reste visible.
/// </summary>
public sealed class MonitorHost : IDisposable
{
    private readonly DesktopAttachment _attachment;
    private readonly List<WidgetHost> _widgets = new();
    private DesktopLayer _currentLayer;
    private bool _disposed;

    public MonitorHost(DisplayMonitor monitor, DesktopAttachment attachment, DesktopLayer layer)
    {
        Monitor = monitor;
        _attachment = attachment;
        _currentLayer = layer;

        var parent = attachment.GetParentFor(layer);
        var origin = new POINT(monitor.Bounds.Left, monitor.Bounds.Top);
        User32.ScreenToClient(parent, ref origin);

        Window = new HostWindow(parent, origin.X, origin.Y, monitor.Bounds.Width, monitor.Bounds.Height,
            $"Haayaa.MonitorHost {monitor.DeviceName}");
        // Un clic sur une zone vide de l'hôte (mode édition) ne doit pas activer le bureau.
        Window.MouseActivateResult = Win32.MA_NOACTIVATE;
        Window.Destroyed += OnWindowDestroyed;

        _attachment.Place(Window, layer, monitor.Bounds);
        UpdateRegion();
        Log.Info($"[hôte] créé pour {monitor} (couche {layer}, parent 0x{User32.GetParent(Window.Handle):X})");
    }

    public DisplayMonitor Monitor { get; private set; }

    public string Key => Monitor.Key;

    public double Scale => Monitor.Scale;

    public HostWindow Window { get; }

    public IReadOnlyList<WidgetHost> Widgets => _widgets;

    /// <summary>L'hôte est temporairement placé au-dessus des icônes (survol en mode « derrière les icônes »).</summary>
    public bool IsRaised { get; private set; }

    /// <summary>Mode édition : l'hôte couvre tout le moniteur (région supprimée).</summary>
    public bool IsEditing { get; private set; }

    /// <summary>La fenêtre a été détruite sans que l'application l'ait demandé (redémarrage d'explorer.exe…).</summary>
    public event Action<MonitorHost>? Lost;

    public bool IsAlive => !_disposed && Window.IsAlive;

    internal void AddWidget(WidgetHost widget)
    {
        if (!_widgets.Contains(widget))
        {
            _widgets.Add(widget);
        }

        UpdateRegion();
    }

    internal void RemoveWidget(WidgetHost widget)
    {
        _widgets.Remove(widget);
        UpdateRegion();
    }

    /// <summary>Place un widget en tête de l'ordre de test de position (premier plan).</summary>
    internal void BringToFront(WidgetHost widget)
    {
        if (_widgets.Remove(widget))
        {
            _widgets.Add(widget);
        }
    }

    /// <summary>Place l'hôte dans la couche voulue (en tenant compte du survol et du mode édition).</summary>
    public void ApplyPlacement(DesktopLayer baseLayer, bool raised, bool editing)
    {
        if (!IsAlive)
        {
            return;
        }

        IsRaised = raised;
        IsEditing = editing;
        var layer = baseLayer == DesktopLayer.AboveIcons || raised || editing ? DesktopLayer.AboveIcons : DesktopLayer.BehindIcons;
        if (layer != _currentLayer || User32.GetParent(Window.Handle) != _attachment.GetParentFor(layer))
        {
            _attachment.Place(Window, layer, Monitor.Bounds);
            _currentLayer = layer;
        }
        else if (layer == DesktopLayer.AboveIcons)
        {
            _attachment.EnsurePlacement(Window, layer, Monitor.Bounds);
        }

        UpdateRegion();
    }

    /// <summary>Vérification périodique (parent, rang, position). Renvoie true si une correction a été faite.</summary>
    public bool EnsurePlacement()
    {
        return IsAlive && _attachment.EnsurePlacement(Window, _currentLayer, Monitor.Bounds);
    }

    /// <summary>Met à jour la géométrie (résolution, position, DPI du moniteur).</summary>
    public void UpdateMonitor(DisplayMonitor monitor)
    {
        var dpiChanged = monitor.Dpi != Monitor.Dpi;
        Monitor = monitor;
        if (!IsAlive)
        {
            return;
        }

        _attachment.Place(Window, _currentLayer, monitor.Bounds);
        foreach (var w in _widgets.ToList())
        {
            w.OnMonitorChanged(dpiChanged);
        }

        UpdateRegion();
    }

    /// <summary>
    /// Région de la fenêtre = union des rectangles des widgets (hors mode édition), pour ne capter
    /// aucun clic en dehors des widgets.
    /// </summary>
    public void UpdateRegion()
    {
        if (!IsAlive)
        {
            return;
        }

        if (IsEditing)
        {
            Window.SetRegion(null);
            return;
        }

        var rects = _widgets.Where(w => w.IsVisible).Select(w => w.ClientRect).ToList();
        Window.SetRegion(rects);
    }

    /// <summary>Widget sous un point écran (pixels physiques).</summary>
    public WidgetHost? HitTest(POINT screenPoint)
    {
        if (!Monitor.Bounds.Contains(screenPoint))
        {
            return null;
        }

        for (var i = _widgets.Count - 1; i >= 0; i--)
        {
            if (_widgets[i].IsVisible && _widgets[i].ScreenRect.Contains(screenPoint))
            {
                return _widgets[i];
            }
        }

        return null;
    }

    /// <summary>Vrai si le focus clavier est dans un des widgets de cet hôte.</summary>
    public bool HasFocusWithin(IntPtr focus)
    {
        return focus != IntPtr.Zero && IsAlive && (focus == Window.Handle || User32.IsChild(Window.Handle, focus));
    }

    /// <summary>Convertit un rectangle écran en coordonnées client de l'hôte.</summary>
    public RECT ScreenToClient(RECT r) => r.Offset(-Monitor.Bounds.Left, -Monitor.Bounds.Top);

    private void OnWindowDestroyed(object? sender, EventArgs e)
    {
        if (!Window.DestroyRequested && !_disposed)
        {
            Log.Warn($"[hôte] la fenêtre de {Monitor.DeviceName} a été détruite par le système (explorer.exe redémarré ?)");
            Lost?.Invoke(this);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var w in _widgets.ToList())
        {
            w.Dispose();
        }

        _widgets.Clear();
        Window.Destroy();
    }
}
