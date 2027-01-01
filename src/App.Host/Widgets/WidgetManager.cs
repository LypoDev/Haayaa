using System.Globalization;
using System.Text.Json.Nodes;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Layout;
using Haayaa.Core.Permissions;
using Haayaa.Core.Settings;
using Haayaa.Core.Storage;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Services;
using Haayaa.Native.Interop;

namespace Haayaa.Host.Widgets;

/// <summary>
/// Fait le lien entre la disposition enregistrée (layout.json) et les widgets affichés :
/// création des instances sur chaque moniteur connecté, ajout, suppression (avec annulation),
/// mise à jour après un changement de permissions, de thème ou de catalogue.
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private readonly DesktopHostManager _desktop;
    private readonly WidgetCatalog _catalog;
    private readonly LayoutStore _layout;
    private readonly PermissionService _permissions;
    private readonly SettingsStore _settings;
    private readonly WidgetStorageService _storage;
    private readonly ThemeService _theme;
    private readonly WallpaperService _wallpaper;
    private readonly SubscriptionHub _hub;
    private readonly Dictionary<string, WidgetHost> _instances = new(StringComparer.Ordinal);
    private readonly Stack<RemovedWidget> _removed = new();
    private WidgetHostServices? _services;
    private bool _disposed;

    private sealed record RemovedWidget(string MonitorKey, WidgetPlacement Placement, int Index, string Name);

    public WidgetManager(DesktopHostManager desktop, WidgetCatalog catalog, LayoutStore layout, PermissionService permissions,
        SettingsStore settings, WidgetStorageService storage, ThemeService theme, WallpaperService wallpaper, SubscriptionHub hub)
    {
        _desktop = desktop;
        _catalog = catalog;
        _layout = layout;
        _permissions = permissions;
        _settings = settings;
        _storage = storage;
        _theme = theme;
        _wallpaper = wallpaper;
        _hub = hub;
    }

    /// <summary>Instances affichées (moniteurs connectés).</summary>
    public IReadOnlyCollection<WidgetHost> Instances => _instances.Values;

    /// <summary>La liste des instances a changé (ajout, suppression, recréation).</summary>
    public event Action? InstancesChanged;

    /// <summary>Une instance a été retirée (annulable tant que <see cref="CanUndoRemove"/>).</summary>
    public event Action<string>? WidgetRemoved;

    public bool CanUndoRemove => _removed.Count > 0;

    public string? LastRemovedName => _removed.Count > 0 ? _removed.Peek().Name : null;

    /// <summary>Branche le gestionnaire (après création des services de l'hôte de widgets).</summary>
    public void Attach(WidgetHostServices services)
    {
        _services = services;
        _desktop.HostAdded += OnHostAdded;
        _desktop.HostRemoving += OnHostRemoving;
        _desktop.HostChanged += OnHostChanged;
        _permissions.Changed += OnPermissionsChanged;
        _catalog.Changed += OnCatalogChanged;
        // ThemeService relaie aussi les changements de fond d'écran et de réglages.
        _theme.Changed += PushStateAll;

        foreach (var host in _desktop.Hosts)
        {
            OnHostAdded(host);
        }
    }

    public WidgetHost? Find(string instanceId) => _instances.TryGetValue(instanceId, out var w) ? w : null;

    // ------------------------------------------------------------------ Moniteurs

    private void OnHostAdded(MonitorHost host)
    {
        if (_disposed || _services is null)
        {
            return;
        }

        var monitor = _layout.GetOrAddMonitor(host.Key);
        monitor.Name = host.Monitor.FriendlyName;
        monitor.DeviceName = host.Monitor.DeviceName;
        AdaptToMonitorSize(host, monitor);
        monitor.LastSeen = DateTimeOffset.Now;
        _layout.MarkDirty();

        foreach (var placement in monitor.Widgets.ToList())
        {
            CreateInstance(placement, host);
        }

        InstancesChanged?.Invoke();
    }

    private void OnHostRemoving(MonitorHost host)
    {
        // Écran retiré ou réaccrochage : on libère les widgets, la disposition est conservée.
        foreach (var w in _instances.Values.Where(w => ReferenceEquals(w.Monitor, host)).ToList())
        {
            DisposeInstance(w);
        }

        InstancesChanged?.Invoke();
    }

    private void OnHostChanged(MonitorHost host)
    {
        var monitor = _layout.GetOrAddMonitor(host.Key);
        AdaptToMonitorSize(host, monitor);
        foreach (var w in _instances.Values.Where(w => ReferenceEquals(w.Monitor, host)))
        {
            w.ApplyBounds();
            w.PushState();
        }
    }

    /// <summary>Résolution du moniteur modifiée : positions adaptées proportionnellement, widgets gardés à l'écran.</summary>
    private void AdaptToMonitorSize(MonitorHost host, MonitorLayout monitor)
    {
        var newW = host.Monitor.WidthDip;
        var newH = host.Monitor.HeightDip;
        var area = new RectD(0, 0, newW, newH);
        var resized = monitor.LastWidth is { } ow && monitor.LastHeight is { } oh && (Math.Abs(ow - newW) > 1 || Math.Abs(oh - newH) > 1);
        foreach (var p in monitor.Widgets)
        {
            var r = resized ? LayoutGeometry.Rescale(p.Rect, monitor.LastWidth!.Value, monitor.LastHeight!.Value, newW, newH) : p.Rect;
            p.Rect = LayoutGeometry.ClampToArea(r, area);
        }

        if (resized)
        {
            Log.Info($"[disposition] {host.Monitor.FriendlyName} : {monitor.LastWidth:0}x{monitor.LastHeight:0} → {newW:0}x{newH:0} DIP, positions adaptées");
        }

        monitor.LastWidth = newW;
        monitor.LastHeight = newH;
        _layout.MarkDirty();
    }

    // ------------------------------------------------------------------ Instances

    private WidgetHost? CreateInstance(WidgetPlacement placement, MonitorHost host)
    {
        if (_services is null || _instances.ContainsKey(placement.InstanceId))
        {
            return null;
        }

        var package = _catalog.Find(placement.WidgetId);
        if (package is null)
        {
            Log.Warn($"[widgets] {placement.WidgetId} introuvable (désinstallé ?) : instance {placement.InstanceId} ignorée");
            return null;
        }

        _permissions.EnsureBuiltInDefaults(package);
        ClampSize(placement, package.Manifest);

        var widget = new WidgetHost(_services, package, placement, host);
        widget.Unloading += _hub.RemoveAll;
        _instances[placement.InstanceId] = widget;
        _ = widget.StartAsync();
        return widget;
    }

    private void DisposeInstance(WidgetHost widget)
    {
        _instances.Remove(widget.InstanceId);
        _hub.RemoveAll(widget);
        widget.Dispose();
    }

    private static void ClampSize(WidgetPlacement p, WidgetManifest m)
    {
        var min = m.EffectiveMinSize;
        var max = m.EffectiveMaxSize;
        if (!m.Resizable)
        {
            p.Width = m.DefaultSize.Width;
            p.Height = m.DefaultSize.Height;
            return;
        }

        var (w, h) = LayoutGeometry.ClampSize(p.Width <= 0 ? m.DefaultSize.Width : p.Width, p.Height <= 0 ? m.DefaultSize.Height : p.Height,
            min.Width, min.Height, max.Width, max.Height);
        p.Width = w;
        p.Height = h;
    }

    /// <summary>
    /// Ajoute un widget sur un moniteur (par défaut le principal), à la première place libre
    /// ou à la position demandée (DIP, relative au moniteur).
    /// </summary>
    public WidgetHost? AddWidget(string widgetId, MonitorHost? target = null, RectD? preferred = null, bool exact = false)
    {
        var package = _catalog.Find(widgetId);
        var host = target ?? _desktop.PrimaryHost;
        if (package is null || host is null)
        {
            Log.Warn($"[widgets] ajout impossible : {(package is null ? "widget inconnu " + widgetId : "aucun écran disponible")}");
            return null;
        }

        var size = package.Manifest.DefaultSize;
        var area = WorkAreaDip(host);
        var occupied = _instances.Values.Where(w => ReferenceEquals(w.Monitor, host)).Select(w => w.Placement.Rect).ToList();
        var grid = _settings.Current.Edit.SnapToGrid ? _settings.Current.Edit.GridSize : 1;
        var rect = exact && preferred is { } p
            ? LayoutGeometry.ClampToArea(new RectD(p.X, p.Y, size.Width, size.Height), area)
            : LayoutGeometry.FindFreeSpot(size.Width, size.Height, area, occupied, grid, 16, preferred);

        var placement = new WidgetPlacement
        {
            InstanceId = WidgetPlacement.NewInstanceId(),
            WidgetId = package.Id,
            Rect = rect,
        };
        _layout.Add(host.Key, placement);
        Log.Info($"[widgets] ajout de {package} sur {host.Monitor.FriendlyName} à {rect}");
        var widget = CreateInstance(placement, host);
        InstancesChanged?.Invoke();
        return widget;
    }

    /// <summary>Retire une instance (annulable). Ses données sont supprimées au prochain démarrage.</summary>
    public bool RemoveWidget(string instanceId)
    {
        var removed = _layout.Remove(instanceId);
        if (removed is null)
        {
            return false;
        }

        var name = _catalog.Find(removed.Value.Placement.WidgetId)?.Manifest.Name ?? removed.Value.Placement.WidgetId;
        _removed.Push(new RemovedWidget(removed.Value.MonitorKey, removed.Value.Placement, removed.Value.Index, name));
        if (_instances.TryGetValue(instanceId, out var widget))
        {
            DisposeInstance(widget);
        }

        Log.Info($"[widgets] {name} ({instanceId}) retiré");
        WidgetRemoved?.Invoke(instanceId);
        InstancesChanged?.Invoke();
        return true;
    }

    /// <summary>Annule la dernière suppression.</summary>
    public bool UndoRemove()
    {
        if (_removed.Count == 0)
        {
            return false;
        }

        var r = _removed.Pop();
        _layout.Restore(r.MonitorKey, r.Placement, r.Index);
        if (_desktop.GetHost(r.MonitorKey) is { } host)
        {
            CreateInstance(r.Placement, host);
        }

        Log.Info($"[widgets] suppression annulée : {r.Name}");
        InstancesChanged?.Invoke();
        return true;
    }

    /// <summary>Met une instance au premier plan (ordre d'empilement sur son moniteur).</summary>
    public void BringToFront(WidgetHost widget)
    {
        User32.SetWindowPos(widget.Window.Handle, Win32.HWND_TOP, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        widget.Monitor.BringToFront(widget);
        _layout.BringToFront(widget.InstanceId);
    }

    /// <summary>Enregistre la position d'une instance (après déplacement ou redimensionnement).</summary>
    public void CommitPlacement(WidgetHost widget)
    {
        var found = _layout.Find(widget.InstanceId);
        if (found is { } f && !string.Equals(f.MonitorKey, widget.Monitor.Key, StringComparison.OrdinalIgnoreCase))
        {
            _layout.Move(widget.InstanceId, widget.Monitor.Key);
        }

        _layout.MarkDirty();
    }

    /// <summary>Enregistre immédiatement la disposition (fin du mode édition, fermeture).</summary>
    public void FlushLayout() => _layout.SaveNow();

    /// <summary>Nombre d'instances d'un widget (tous écrans confondus, y compris déconnectés).</summary>
    public int CountInstances(string widgetId) =>
        _layout.AllPlacements().Count(p => string.Equals(p.Placement.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Recharge toutes les pages des widgets.</summary>
    public void ReloadAll()
    {
        foreach (var w in _instances.Values)
        {
            w.Reload();
        }
    }

    /// <summary>Renvoie l'état courant à tous les widgets (thème, mode édition…).</summary>
    public void PushStateAll()
    {
        var dark = _theme.IsDark;
        foreach (var w in _instances.Values)
        {
            w.ApplyColorScheme(dark);
            w.PushState();
        }
    }

    /// <summary>Widgets placés sur des moniteurs actuellement déconnectés.</summary>
    public IReadOnlyList<(string MonitorKey, string MonitorName, WidgetPlacement Placement)> GetOffscreenPlacements()
    {
        var connected = _desktop.Hosts.Select(h => h.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _layout.Document.Monitors
            .Where(m => !connected.Contains(m.Key))
            .SelectMany(m => m.Value.Widgets.Select(w => (m.Key, m.Value.Name ?? m.Key, w)))
            .ToList();
    }

    /// <summary>Ramène sur l'écran principal les widgets des écrans déconnectés.</summary>
    public int BringBackOffscreenWidgets()
    {
        var primary = _desktop.PrimaryHost;
        if (primary is null)
        {
            return 0;
        }

        var moved = 0;
        foreach (var (_, _, placement) in GetOffscreenPlacements())
        {
            var area = WorkAreaDip(primary);
            var occupied = _instances.Values.Where(w => ReferenceEquals(w.Monitor, primary)).Select(w => w.Placement.Rect).ToList();
            placement.Rect = LayoutGeometry.FindFreeSpot(placement.Width, placement.Height, area, occupied, 16, 16);
            _layout.Move(placement.InstanceId, primary.Key);
            CreateInstance(placement, primary);
            moved++;
        }

        if (moved > 0)
        {
            Log.Info($"[disposition] {moved} widget(s) ramené(s) sur l'écran principal");
            InstancesChanged?.Invoke();
        }

        return moved;
    }

    /// <summary>Zone de travail du moniteur (hors barre des tâches), en DIP relatifs au moniteur.</summary>
    public static RectD WorkAreaDip(MonitorHost host)
    {
        var m = host.Monitor;
        var s = m.Scale;
        return new RectD((m.WorkArea.Left - m.Bounds.Left) / s, (m.WorkArea.Top - m.Bounds.Top) / s, m.WorkArea.Width / s, m.WorkArea.Height / s);
    }

    // ------------------------------------------------------------------ Réactions

    private void OnPermissionsChanged(string widgetId)
    {
        // Les permissions influencent l'environnement (réseau), la CSP et l'API : on recrée les instances.
        foreach (var w in _instances.Values.Where(w => w.WidgetId == widgetId).ToList())
        {
            Log.Info($"[widgets] permissions de {widgetId} modifiées : recréation de {w.InstanceId}");
            _hub.RemoveAll(w);
            _ = w.RecreateAsync();
        }
    }

    private void OnCatalogChanged()
    {
        foreach (var w in _instances.Values.ToList())
        {
            var package = _catalog.Find(w.WidgetId);
            if (package is null)
            {
                // Widget désinstallé : ses instances disparaissent de la disposition.
                _layout.Remove(w.InstanceId);
                DisposeInstance(w);
            }
            else if (!ReferenceEquals(package, w.Package))
            {
                _ = w.RecreateAsync(package);
            }
        }

        // Widget installé que la disposition attendait (réglages repris d'un autre ordinateur, par exemple) : il reprend sa place.
        foreach (var host in _desktop.Hosts)
        {
            foreach (var placement in _layout.GetOrAddMonitor(host.Key).Widgets.Where(p => _catalog.Find(p.WidgetId) is not null).ToList())
            {
                CreateInstance(placement, host);
            }
        }

        InstancesChanged?.Invoke();
    }

    // ------------------------------------------------------------------ État envoyé aux widgets

    /// <summary>État envoyé à un widget : identité, permissions, thème, fond flouté, mode édition, géométrie.</summary>
    public JsonObject BuildState(WidgetHost w)
    {
        var permissions = new JsonArray();
        foreach (var p in w.EffectivePermissions)
        {
            permissions.Add(p);
        }

        var wallpaperAccess = w.HasPermission(WidgetPermissions.ThemeRead);
        JsonNode? backdrop = null;
        if (_settings.Current.Appearance.Blur && _wallpaper.GetBackdrop(w.Monitor.Key) is { } b)
        {
            backdrop = new JsonObject
            {
                ["url"] = $"{AppInfo.AppOrigin}/backdrop/{b.Id}.jpg",
                ["width"] = Math.Round(w.Monitor.Monitor.WidthDip, 2),
                ["height"] = Math.Round(w.Monitor.Monitor.HeightDip, 2),
                ["x"] = Math.Round(w.Placement.X, 2),
                ["y"] = Math.Round(w.Placement.Y, 2),
            };
        }

        var edit = _settings.Current.Edit;
        return new JsonObject
        {
            ["widget"] = new JsonObject
            {
                ["id"] = w.WidgetId,
                ["instanceId"] = w.InstanceId,
                ["name"] = w.Package.Manifest.Name,
                ["version"] = w.Package.Manifest.Version,
                ["resizable"] = w.Package.Manifest.Resizable,
                ["builtIn"] = w.Package.IsBuiltIn,
            },
            ["permissions"] = permissions,
            ["theme"] = _theme.BuildThemeJson(wallpaperAccess),
            ["backdrop"] = backdrop,
            ["editMode"] = _desktop.EditMode,
            ["grid"] = edit.SnapToGrid ? edit.GridSize : 0,
            ["size"] = new JsonObject { ["width"] = w.Placement.Width, ["height"] = w.Placement.Height },
            ["monitor"] = new JsonObject
            {
                ["scale"] = w.Monitor.Scale,
                ["name"] = w.Monitor.Monitor.FriendlyName,
                ["width"] = Math.Round(w.Monitor.Monitor.WidthDip, 2),
                ["height"] = Math.Round(w.Monitor.Monitor.HeightDip, 2),
            },
            ["locale"] = CultureInfo.CurrentCulture.Name,
            ["appVersion"] = AppInfo.Version,
        };
    }

    // ------------------------------------------------------------------ Nettoyage

    /// <summary>
    /// Supprime les données (stockage, profils WebView2) des instances qui ne sont plus dans la disposition.
    /// À appeler au démarrage, avant la création des environnements WebView2.
    /// </summary>
    public static void CleanupOrphanData(LayoutStore layout, WidgetStorageService storage, string webViewRoot)
    {
        var alive = layout.AllPlacements().Select(p => p.Placement.InstanceId).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var id in storage.ListStoredInstances())
        {
            if (!alive.Contains(id) && LayoutStore.IsValidInstanceId(id) && !id.StartsWith("selftest", StringComparison.Ordinal))
            {
                storage.Delete(id);
                removed++;
            }
        }

        foreach (var env in new[] { "Offline", "Network" })
        {
            var dir = Path.Combine(webViewRoot, env, "EBWebView");
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var profile in Directory.EnumerateDirectories(dir, "WV2Profile_w-*"))
            {
                var id = Path.GetFileName(profile)["WV2Profile_w-".Length..];
                if (alive.Contains(id))
                {
                    continue;
                }

                try
                {
                    Directory.Delete(profile, recursive: true);
                    removed++;
                }
                catch (Exception ex)
                {
                    Log.Debug($"[nettoyage] {profile} : {ex.Message}");
                }
            }
        }

        if (removed > 0)
        {
            Log.Info($"[nettoyage] données de {removed} instance(s) supprimée(s)");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _desktop.HostAdded -= OnHostAdded;
        _desktop.HostRemoving -= OnHostRemoving;
        _desktop.HostChanged -= OnHostChanged;
        _permissions.Changed -= OnPermissionsChanged;
        _catalog.Changed -= OnCatalogChanged;
        foreach (var w in _instances.Values.ToList())
        {
            DisposeInstance(w);
        }
    }
}
