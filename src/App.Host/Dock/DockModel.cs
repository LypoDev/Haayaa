using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Native.Interop;
using Haayaa.Native.Taskbar;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Dock;

public enum DockItemKind
{
    App,

    /// <summary>Séparateur entre les applications épinglées et les autres applications ouvertes.</summary>
    Separator,
}

/// <summary>Élément du dock : application épinglée et/ou ouverte (ses fenêtres), ou séparateur.</summary>
public sealed class DockItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private ImageSource? _icon;
    private bool _isActive;
    private bool _needsAttention;
    private IReadOnlyList<TaskWindow> _windows = Array.Empty<TaskWindow>();

    public DockItem(string key, DockItemKind kind)
    {
        Key = key;
        Kind = kind;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Identifiant stable (épingle : chemin ; application ouverte : clé de regroupement).</summary>
    public string Key { get; }

    public DockItemKind Kind { get; }

    /// <summary>Épingle correspondante (null pour une application ouverte non épinglée).</summary>
    public ResolvedPin? Pin { get; internal set; }

    public bool IsPinned => Pin is not null;

    /// <summary>Fenêtres ouvertes de l'application (ordre Z, la plus haute d'abord).</summary>
    public IReadOnlyList<TaskWindow> Windows
    {
        get => _windows;
        internal set
        {
            // Relu à chaque actualisation : on ne notifie que si quelque chose a changé (fenêtres, titres, réduction).
            if (_windows.Count == value.Count && _windows.SequenceEqual(value))
            {
                return;
            }

            var wasRunning = IsRunning;
            var countChanged = _windows.Count != value.Count;
            _windows = value;
            if (wasRunning != IsRunning)
            {
                OnChanged(nameof(IsRunning));
            }

            if (countChanged)
            {
                OnChanged(nameof(WindowCount));
            }

            OnChanged(nameof(Windows));
        }
    }

    public bool IsRunning => _windows.Count > 0;

    public int WindowCount => _windows.Count;

    public string Name
    {
        get => _name;
        internal set => Set(ref _name, value);
    }

    public ImageSource? Icon
    {
        get => _icon;
        internal set => Set(ref _icon, value);
    }

    /// <summary>Une fenêtre de l'application est au premier plan.</summary>
    public bool IsActive
    {
        get => _isActive;
        internal set => Set(ref _isActive, value);
    }

    /// <summary>Une fenêtre demande l'attention (clignotement).</summary>
    public bool NeedsAttention
    {
        get => _needsAttention;
        internal set => Set(ref _needsAttention, value);
    }

    /// <summary>Source de l'icône actuellement chargée (évite de la recharger).</summary>
    internal string? IconKey { get; set; }

    /// <summary>Texte de l'info-bulle.</summary>
    public string ToolTipText => WindowCount switch
    {
        0 => Name,
        1 => _windows[0].Title is { Length: > 0 } t && !string.Equals(t, Name, StringComparison.CurrentCultureIgnoreCase) ? $"{Name} — {t}" : Name,
        _ => $"{Name} — {WindowCount} fenêtres",
    };

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnChanged(name);
    }

    private void OnChanged(string? name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(Name) or nameof(Windows))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTipText)));
        }
    }
}

/// <summary>
/// Contenu du dock : épingles puis applications ouvertes non épinglées, tenu à jour à partir du crochet shell
/// (création, destruction, activation, clignotement des fenêtres) avec une relecture périodique de secours.
/// </summary>
public sealed class DockModel : IDisposable
{
    private readonly ShellHook _hook;
    private readonly MessageWindow _messages;
    private readonly IconLoader _icons;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<IntPtr, TaskWindow> _windows = new();
    private readonly Dictionary<IntPtr, long> _activation = new();
    private readonly HashSet<IntPtr> _attention = new();
    private readonly List<string> _runningOrder = new();
    private readonly Dictionary<string, DockItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _safetyRefresh;
    private readonly DispatcherTimer _coalesce;
    private List<ResolvedPin> _pins = new();
    private List<IntPtr> _zOrder = new();
    private long _activationCounter;
    private IntPtr _foreground;
    private bool _showRunningApps = true;
    private int _iconPixels = 64;

    public DockModel(MessageWindow messages, IconLoader icons)
    {
        _icons = icons;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _hook = new ShellHook(messages);
        _hook.WindowCreated += _ => ScheduleRefresh();
        _hook.WindowDestroyed += OnWindowDestroyed;
        _hook.WindowRedraw += _ => ScheduleRefresh();
        _hook.RefreshNeeded += ScheduleRefresh;
        _hook.WindowActivated += OnWindowActivated;
        _hook.WindowFlash += OnWindowFlash;

        _coalesce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _coalesce.Tick += (_, _) =>
        {
            _coalesce.Stop();
            Refresh();
        };

        // Filet de sécurité : certaines fenêtres changent sans notification (titre, masquage DWM).
        _safetyRefresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(_hook.IsRegistered ? 3 : 1) };
        _safetyRefresh.Tick += (_, _) => Refresh();
        _safetyRefresh.Start();
        _messages = messages;
        _messages.TaskbarCreated += OnTaskbarCreated;
        _foreground = User32.GetForegroundWindow();
    }

    /// <summary>Éléments affichés (épingles, séparateur, applications ouvertes).</summary>
    public ObservableCollection<DockItem> Items { get; } = new();

    /// <summary>Une application a été lancée depuis le dock (animation de rebond).</summary>
    public event Action<DockItem>? Launched;

    /// <summary>Un lancement a échoué (message d'erreur).</summary>
    public event Action<string, string>? LaunchFailed;

    public IReadOnlyList<ResolvedPin> Pins => _pins;

    /// <summary>Vrai si le crochet shell (notifications de fenêtres) est actif.</summary>
    public bool HookRegistered => _hook.IsRegistered;

    /// <summary>
    /// Fenêtre du dock. Elle n'est au premier plan que le temps d'un menu ou d'un panneau : l'application en cours garde
    /// son repère d'application active.
    /// </summary>
    public IntPtr DockHandle { get; set; }

    /// <summary>Affiche aussi les applications ouvertes non épinglées.</summary>
    public bool ShowRunningApps
    {
        get => _showRunningApps;
        set
        {
            if (_showRunningApps != value)
            {
                _showRunningApps = value;
                Rebuild();
            }
        }
    }

    /// <summary>Taille des icônes à charger (pixels physiques).</summary>
    public int IconPixels
    {
        get => _iconPixels;
        set
        {
            if (_iconPixels == value)
            {
                return;
            }

            _iconPixels = value;
            foreach (var item in _items.Values)
            {
                item.IconKey = null;
            }

            Rebuild();
        }
    }

    /// <summary>Remplace les épingles (ordre compris).</summary>
    public void SetPins(IEnumerable<DockPin> pins)
    {
        _pins = pins.Where(p => !string.IsNullOrWhiteSpace(p.Path)).Select(ResolvedPin.Resolve).ToList();
        Rebuild();
    }

    /// <summary>Relit la liste des fenêtres puis reconstruit le dock.</summary>
    public void Refresh()
    {
        var handles = TaskbarWindows.Enumerate();
        var alive = new HashSet<IntPtr>(handles);
        foreach (var dead in _windows.Keys.Where(h => !alive.Contains(h)).ToList())
        {
            _windows.Remove(dead);
            _activation.Remove(dead);
            _attention.Remove(dead);
        }

        foreach (var h in handles)
        {
            if (_windows.TryGetValue(h, out var known))
            {
                var title = User32.GetWindowTitle(h);
                var minimized = User32.IsIconic(h);
                if (title != known.Title || minimized != known.IsMinimized)
                {
                    _windows[h] = known with { Title = title, IsMinimized = minimized };
                }
            }
            else
            {
                _windows[h] = TaskbarWindows.Describe(h);
            }
        }

        _zOrder = handles;
        if (User32.GetForegroundWindow() is var foreground && foreground != DockHandle)
        {
            _foreground = foreground;
        }

        Rebuild();
    }

    /// <summary>Clic sur un élément : lance l'application, active sa dernière fenêtre, la réduit ou passe à la suivante.</summary>
    public void Click(DockItem item, bool newInstance)
    {
        if (item.Kind != DockItemKind.App)
        {
            return;
        }

        if (newInstance || !item.IsRunning)
        {
            Launch(item);
            return;
        }

        var fg = User32.GetForegroundWindow();
        var windows = item.Windows;
        if (windows.Any(w => w.Handle == fg))
        {
            if (windows.Count == 1)
            {
                TaskbarWindows.Minimize(fg);
            }
            else
            {
                // Plusieurs fenêtres : on passe à celle qui n'a pas été vue depuis le plus longtemps.
                var next = windows.Where(w => w.Handle != fg).OrderBy(w => _activation.GetValueOrDefault(w.Handle)).First();
                TaskbarWindows.Activate(next.Handle);
            }

            return;
        }

        var target = windows.OrderByDescending(w => _activation.GetValueOrDefault(w.Handle)).ThenBy(w => w.IsMinimized).First();
        TaskbarWindows.Activate(target.Handle);
    }

    /// <summary>Ouvre l'application (nouvelle instance si elle est déjà ouverte).</summary>
    public void Launch(DockItem item)
    {
        string? path;
        string? args = null;
        if (item.Pin is { } pin)
        {
            path = pin.Pin.Path;
            args = pin.Pin.Arguments;
        }
        else
        {
            path = item.Windows.Select(DockApps.LaunchPathFor).FirstOrDefault(p => p is not null);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var error = DockApps.Launch(path, args);
        if (error is null)
        {
            Launched?.Invoke(item);
        }
        else
        {
            LaunchFailed?.Invoke(item.Name, error);
        }
    }

    /// <summary>Ferme toutes les fenêtres de l'application.</summary>
    public void CloseAll(DockItem item)
    {
        foreach (var w in item.Windows)
        {
            TaskbarWindows.Close(w.Handle);
        }
    }

    /// <summary>Fenêtres ouvertes connues (pour le diagnostic).</summary>
    public int WindowCount => _windows.Count;

    private void OnTaskbarCreated()
    {
        // Explorateur redémarré : réinscription au crochet shell puis relecture des fenêtres.
        _hook.Reregister();
        ScheduleRefresh();
    }

    public void Dispose()
    {
        _safetyRefresh.Stop();
        _messages.TaskbarCreated -= OnTaskbarCreated;
        _coalesce.Stop();
        _hook.Dispose();
    }

    private void ScheduleRefresh()
    {
        if (!_coalesce.IsEnabled)
        {
            _coalesce.Start();
        }
    }

    private void OnWindowDestroyed(IntPtr hwnd)
    {
        if (_windows.Remove(hwnd))
        {
            _activation.Remove(hwnd);
            _attention.Remove(hwnd);
            _zOrder.Remove(hwnd);
            Rebuild();
        }
    }

    private void OnWindowActivated(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero && User32.GetForegroundWindow() == DockHandle)
        {
            return; // menu ou panneau du dock ouvert (Windows annonce zéro : le dock n'est pas une application)
        }

        _foreground = hwnd;
        if (hwnd != IntPtr.Zero)
        {
            _activation[hwnd] = ++_activationCounter;
            _attention.Remove(hwnd);
            if (!_windows.ContainsKey(hwnd))
            {
                ScheduleRefresh();
            }
        }

        UpdateStates();
    }

    private void OnWindowFlash(IntPtr hwnd)
    {
        if (hwnd != _foreground && _windows.ContainsKey(hwnd))
        {
            _attention.Add(hwnd);
            UpdateStates();
        }
    }

    /// <summary>Recalcule la liste des éléments et la synchronise avec <see cref="Items"/> (instances réutilisées).</summary>
    private void Rebuild()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(Rebuild);
            return;
        }

        var ordered = _zOrder.Where(_windows.ContainsKey).Select(h => _windows[h]).ToList();
        var assigned = new HashSet<IntPtr>();
        var desired = new List<DockItem>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pin in _pins)
        {
            var key = "pin:" + pin.Pin.Path + "|" + pin.Pin.Arguments;
            while (!usedKeys.Add(key))
            {
                key += "+";
            }

            var item = GetItem(key, DockItemKind.App);
            item.Pin = pin;
            item.Name = pin.Name;
            var wins = ordered.Where(w => !assigned.Contains(w.Handle) && pin.Matches(w)).ToList();
            foreach (var w in wins)
            {
                assigned.Add(w.Handle);
            }

            item.Windows = wins;
            EnsureIcon(item, new[] { pin.IconSource }.Concat(wins.SelectMany(DockApps.IconSourcesFor)), wins.FirstOrDefault());
            desired.Add(item);
        }

        if (_showRunningApps)
        {
            var groups = ordered.Where(w => !assigned.Contains(w.Handle)).GroupBy(w => w.GroupKey).ToList();
            foreach (var g in groups)
            {
                if (!_runningOrder.Contains(g.Key))
                {
                    _runningOrder.Add(g.Key);
                }
            }

            _runningOrder.RemoveAll(k => groups.All(g => g.Key != k));
            var running = new List<DockItem>();
            foreach (var key in _runningOrder)
            {
                var wins = groups.First(g => g.Key == key).ToList();
                var item = GetItem("run:" + key, DockItemKind.App);
                item.Pin = null;
                item.Name = DockApps.DisplayNameFor(wins[0]);
                item.Windows = wins;
                EnsureIcon(item, wins.SelectMany(DockApps.IconSourcesFor), wins[0]);
                running.Add(item);
            }

            if (running.Count > 0 && desired.Count > 0)
            {
                desired.Add(GetItem("sep", DockItemKind.Separator));
            }

            desired.AddRange(running);
        }

        // Synchronisation minimale de la collection observable.
        for (var i = 0; i < desired.Count; i++)
        {
            var current = Items.IndexOf(desired[i]);
            if (current == i)
            {
                continue;
            }

            if (current >= 0)
            {
                Items.Move(current, i);
            }
            else
            {
                Items.Insert(i, desired[i]);
            }
        }

        while (Items.Count > desired.Count)
        {
            Items.RemoveAt(Items.Count - 1);
        }

        foreach (var stale in _items.Where(kv => !desired.Contains(kv.Value)).Select(kv => kv.Key).ToList())
        {
            _items.Remove(stale);
        }

        UpdateStates();
    }

    private DockItem GetItem(string key, DockItemKind kind)
    {
        if (!_items.TryGetValue(key, out var item))
        {
            item = new DockItem(key, kind);
            _items[key] = item;
        }

        return item;
    }

    private void UpdateStates()
    {
        foreach (var item in Items)
        {
            item.IsActive = item.Windows.Any(w => w.Handle == _foreground);
            item.NeedsAttention = item.Windows.Any(w => _attention.Contains(w.Handle));
        }
    }

    /// <summary>Charge l'icône (première source qui fonctionne, puis icône de la fenêtre en dernier recours).</summary>
    private async void EnsureIcon(DockItem item, IEnumerable<string> sources, TaskWindow? window)
    {
        var list = sources.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var key = (list.FirstOrDefault() ?? "hwnd:" + window?.Handle) + "|" + _iconPixels;
        if (item.IconKey == key)
        {
            return;
        }

        item.IconKey = key;
        try
        {
            ImageSource? icon = null;
            foreach (var source in list)
            {
                icon = await _icons.GetAsync(source, _iconPixels);
                if (icon is not null)
                {
                    break;
                }
            }

            if (icon is null && window is not null)
            {
                icon = await _icons.GetWindowIconAsync(window.Handle);
            }

            if (item.IconKey == key)
            {
                item.Icon = icon;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[dock] icône de {item.Name} : {ex.Message}");
        }
    }
}
