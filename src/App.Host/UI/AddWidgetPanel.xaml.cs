using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;
using Haayaa.Native.Monitors;

namespace Haayaa.Host.UI;

/// <summary>Un widget installé, tel qu'affiché dans le panneau « Ajouter un widget ».</summary>
public sealed class CatalogItem
{
    private static readonly string[] s_tileColors = { "#6C7BFF", "#2FA8A0", "#E0794A", "#C25CD6", "#3D8FE0", "#D9A03A", "#4CAF6A", "#E05A7A" };

    public CatalogItem(WidgetPackage package, int instances)
    {
        Package = package;
        var m = package.Manifest;
        Name = m.Name;
        Description = string.IsNullOrWhiteSpace(m.Description) ? "Aucune description." : m.Description;
        Meta = $"{(string.IsNullOrWhiteSpace(m.Author) ? "Auteur inconnu" : m.Author)} · v{m.Version}" +
               (package.IsBuiltIn ? " · intégré" : " · installé");
        Permissions = m.Permissions.Where(WidgetPermissions.IsKnown).Select(WidgetPermissions.Describe).ToList();
        Icon = WidgetIcons.Load(package);
        Glyph = GlyphFor(m.Category, m.Id);
        var color = (Color)ColorConverter.ConvertFromString(s_tileColors[Math.Abs(StableHash(m.Id)) % s_tileColors.Length]);
        TileBrush = new LinearGradientBrush(color, Color.Multiply(color, 0.72f) with { A = 255 }, 45);
        TileBrush.Freeze();
        InstancesText = instances switch
        {
            0 => string.Empty,
            1 => "Déjà sur le bureau",
            _ => $"Déjà sur le bureau ({instances})",
        };
    }

    public WidgetPackage Package { get; }

    public string Id => Package.Id;

    public string Name { get; }

    public string Description { get; }

    public string Meta { get; }

    public IReadOnlyList<PermissionInfo> Permissions { get; }

    public ImageSource? Icon { get; }

    public string Glyph { get; }

    public Brush TileBrush { get; }

    public string InstancesText { get; }

    public Visibility InstancesVisibility => InstancesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var q = query.Trim();
        return Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               Description.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               (Package.Manifest.Category?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
               Package.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Icône (Segoe Fluent Icons) selon la catégorie du widget.</summary>
    public static string GlyphFor(string? category, string id)
    {
        var key = (category ?? string.Empty).ToLowerInvariant() + " " + id.ToLowerInvariant();
        return key switch
        {
            _ when key.Contains("clock") || key.Contains("horloge") || key.Contains("time") => "\uE823",
            _ when key.Contains("system") || key.Contains("monitor") => "\uE9D9",
            _ when key.Contains("calendar") || key.Contains("calendrier") => "\uE787",
            _ when key.Contains("timer") || key.Contains("minuteur") || key.Contains("pomodoro") => "\uE916",
            _ when key.Contains("todo") || key.Contains("task") || key.Contains("tâche") => "\uE73A",
            _ when key.Contains("weather") || key.Contains("météo") || key.Contains("meteo") => "\uE753",
            _ when key.Contains("note") => "\uE70B",
            _ when key.Contains("media") || key.Contains("music") || key.Contains("musique") => "\uE8D6",
            _ => "\uECA5",
        };
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 23;
            foreach (var c in s)
            {
                h = h * 31 + c;
            }

            return h;
        }
    }
}

/// <summary>
/// Panneau « Ajouter un widget » : liste des widgets installés (intégrés et tiers), recherche,
/// ajout en un clic ou par glisser-déposer d'une carte sur le bureau.
/// </summary>
public partial class AddWidgetPanel : Window
{
    private List<CatalogItem> _items = new();
    private DisplayMonitor? _monitor;
    private CatalogItem? _pressed;
    private Point _pressPoint;

    public AddWidgetPanel()
    {
        InitializeComponent();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>Ajout en un clic (place libre sur l'écran du panneau).</summary>
    public event Action<CatalogItem>? AddRequested;

    /// <summary>Glisser-déposer : la carte a quitté le panneau, le bouton étant toujours enfoncé.</summary>
    public event Action<CatalogItem>? DragOut;

    public event Action? InstallRequested;

    public event Action? OpenFolderRequested;

    public void ShowOn(DisplayMonitor monitor, IEnumerable<CatalogItem> items)
    {
        _monitor = monitor;
        SetItems(items);
        if (!IsVisible)
        {
            Left = -10000;
            Top = -10000;
            Show();
        }

        Reposition();
        Activate();
        SearchBox.Focus();
    }

    public void SetItems(IEnumerable<CatalogItem> items)
    {
        _items = items.OrderBy(i => i.Package.IsBuiltIn ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ApplyFilter();
    }

    private void Reposition()
    {
        if (_monitor is not null && IsVisible)
        {
            // Sous la barre d'édition (à gauche), sur toute la hauteur disponible.
            WindowPositioning.PlaceLeftPanel(this, _monitor, 420, 4, 4);
        }
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text;
        var visible = _items.Where(i => i.Matches(query)).ToList();
        ItemsList.ItemsSource = visible;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _items.Count switch
        {
            0 => "Aucun widget installé",
            1 => "1 widget disponible",
            _ => $"{_items.Count} widgets disponibles",
        };
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CatalogItem item)
        {
            AddRequested?.Invoke(item);
        }
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && FindAncestor<Button>(src) is not null)
        {
            return; // clic sur « Ajouter »
        }

        if (sender is FrameworkElement { Tag: CatalogItem item } card)
        {
            _pressed = item;
            _pressPoint = e.GetPosition(this);
            card.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnCardMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var p = e.GetPosition(this);
        var outside = p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight;
        if (outside && (Math.Abs(p.X - _pressPoint.X) > 12 || Math.Abs(p.Y - _pressPoint.Y) > 12))
        {
            var item = _pressed;
            _pressed = null;
            ((UIElement)sender).ReleaseMouseCapture();
            DragOut?.Invoke(item);
        }
    }

    private void OnCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    private void OnCardLostCapture(object sender, MouseEventArgs e) => _pressed = null;

    private void OnInstall(object sender, RoutedEventArgs e) => InstallRequested?.Invoke();

    private void OnOpenFolder(object sender, RoutedEventArgs e) => OpenFolderRequested?.Invoke();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private static T? FindAncestor<T>(DependencyObject? d)
        where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t)
            {
                return t;
            }

            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }

        return null;
    }
}
