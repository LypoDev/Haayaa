using System.Text.Json;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Settings;

namespace Haayaa.Core.Layout;

/// <summary>
/// Disposition des widgets, par moniteur (%APPDATA%\Haayaa\layout.json). Les moniteurs absents sont
/// conservés : leurs widgets réapparaissent quand l'écran est reconnecté.
/// L'enregistrement est automatique et différé (<see cref="MarkDirty"/>).
/// </summary>
public sealed class LayoutStore : IDisposable
{
    private readonly string _path;
    private readonly DebouncedAction _save;
    private readonly object _lock = new();

    private LayoutStore(string path, LayoutDocument document)
    {
        _path = path;
        Document = document;
        _save = new DebouncedAction(TimeSpan.FromMilliseconds(600), SaveNow);
    }

    public LayoutDocument Document { get; }

    /// <summary>Vrai si le fichier n'existait pas (premier lancement).</summary>
    public bool IsNew { get; private set; }

    public static LayoutStore Load(string path)
    {
        LayoutDocument? doc = null;
        var text = AtomicFile.ReadAllTextOrNull(path);
        if (text is not null)
        {
            try
            {
                doc = JsonSerializer.Deserialize<LayoutDocument>(text, JsonDefaults.Files);
            }
            catch (JsonException ex)
            {
                Log.Warn($"[disposition] fichier illisible, disposition vide ({ex.Message})");
                SettingsStore.TryBackupCorrupted(path);
            }
        }

        var isNew = doc is null;
        doc ??= new LayoutDocument();
        doc.Monitors = new Dictionary<string, MonitorLayout>(doc.Monitors ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var m in doc.Monitors.Values)
        {
            m.Widgets ??= new();
            m.Widgets.RemoveAll(w => string.IsNullOrWhiteSpace(w.InstanceId) || string.IsNullOrWhiteSpace(w.WidgetId) ||
                                     !IsValidInstanceId(w.InstanceId));
        }

        return new LayoutStore(path, doc) { IsNew = isNew };
    }

    /// <summary>Identifiant d'instance sûr (utilisé dans des noms de fichiers).</summary>
    public static bool IsValidInstanceId(string id) =>
        id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Disposition d'un moniteur (créée si besoin).</summary>
    public MonitorLayout GetOrAddMonitor(string key)
    {
        lock (_lock)
        {
            if (!Document.Monitors.TryGetValue(key, out var m))
            {
                Document.Monitors[key] = m = new MonitorLayout();
            }

            return m;
        }
    }

    /// <summary>Toutes les instances, avec la clé de leur moniteur.</summary>
    public IReadOnlyList<(string MonitorKey, WidgetPlacement Placement)> AllPlacements()
    {
        lock (_lock)
        {
            return Document.Monitors.SelectMany(m => m.Value.Widgets.Select(w => (m.Key, w))).ToList();
        }
    }

    public (string MonitorKey, WidgetPlacement Placement)? Find(string instanceId)
    {
        lock (_lock)
        {
            foreach (var (key, monitor) in Document.Monitors)
            {
                var p = monitor.Widgets.FirstOrDefault(w => w.InstanceId == instanceId);
                if (p is not null)
                {
                    return (key, p);
                }
            }

            return null;
        }
    }

    public void Add(string monitorKey, WidgetPlacement placement)
    {
        lock (_lock)
        {
            GetOrAddMonitor(monitorKey).Widgets.Add(placement);
        }

        MarkDirty();
    }

    /// <summary>Retire une instance. Renvoie le moniteur et la position retirés (pour annulation).</summary>
    public (string MonitorKey, WidgetPlacement Placement, int Index)? Remove(string instanceId)
    {
        (string, WidgetPlacement, int)? removed = null;
        lock (_lock)
        {
            foreach (var (key, monitor) in Document.Monitors)
            {
                var index = monitor.Widgets.FindIndex(w => w.InstanceId == instanceId);
                if (index >= 0)
                {
                    removed = (key, monitor.Widgets[index], index);
                    monitor.Widgets.RemoveAt(index);
                    break;
                }
            }
        }

        if (removed is not null)
        {
            MarkDirty();
        }

        return removed;
    }

    /// <summary>Réinsère une instance retirée (annulation).</summary>
    public void Restore(string monitorKey, WidgetPlacement placement, int index)
    {
        lock (_lock)
        {
            var list = GetOrAddMonitor(monitorKey).Widgets;
            list.Insert(Math.Clamp(index, 0, list.Count), placement);
        }

        MarkDirty();
    }

    /// <summary>Déplace une instance vers un autre moniteur (la position est à mettre à jour par l'appelant).</summary>
    public void Move(string instanceId, string toMonitorKey)
    {
        lock (_lock)
        {
            foreach (var monitor in Document.Monitors.Values)
            {
                var p = monitor.Widgets.FirstOrDefault(w => w.InstanceId == instanceId);
                if (p is not null)
                {
                    monitor.Widgets.Remove(p);
                    GetOrAddMonitor(toMonitorKey).Widgets.Add(p);
                    break;
                }
            }
        }

        MarkDirty();
    }

    /// <summary>Place une instance au premier plan de son moniteur (dernière de la liste).</summary>
    public void BringToFront(string instanceId)
    {
        lock (_lock)
        {
            foreach (var monitor in Document.Monitors.Values)
            {
                var p = monitor.Widgets.FirstOrDefault(w => w.InstanceId == instanceId);
                if (p is not null && monitor.Widgets[^1] != p)
                {
                    monitor.Widgets.Remove(p);
                    monitor.Widgets.Add(p);
                    break;
                }
            }
        }

        MarkDirty();
    }

    /// <summary>Programme un enregistrement (regroupé).</summary>
    public void MarkDirty() => _save.Trigger();

    public void SaveNow()
    {
        try
        {
            string json;
            lock (_lock)
            {
                json = JsonSerializer.Serialize(Document, JsonDefaults.Files);
            }

            AtomicFile.WriteAllText(_path, json);
        }
        catch (Exception ex)
        {
            Log.Error("[disposition] enregistrement impossible", ex);
        }
    }

    public void Dispose()
    {
        _save.Flush();
        _save.Dispose();
    }
}
