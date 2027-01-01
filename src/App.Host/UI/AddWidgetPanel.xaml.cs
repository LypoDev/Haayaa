using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;
using Haayaa.Host.Services;
using Haayaa.Native.Monitors;

namespace Haayaa.Host.UI;

/// <summary>Carte d'un widget : installé (<see cref="CatalogItem"/>) ou à télécharger (<see cref="GalleryItem"/>).</summary>
public abstract class WidgetCard
{
    private static readonly string[] s_tileColors = { "#6C7BFF", "#2FA8A0", "#E0794A", "#C25CD6", "#3D8FE0", "#D9A03A", "#4CAF6A", "#E05A7A" };

    protected WidgetCard(WidgetManifest m, string origin)
    {
        Id = m.Id;
        Category = m.Category;
        Name = m.Name;
        Description = string.IsNullOrWhiteSpace(m.Description) ? "Aucune description." : m.Description;
        Meta = $"{(string.IsNullOrWhiteSpace(m.Author) ? "Auteur inconnu" : m.Author)} · v{m.Version} · {origin}";
        Permissions = m.Permissions.Where(WidgetPermissions.IsKnown).Select(WidgetPermissions.Describe).ToList();
        Glyph = GlyphFor(m.Category, m.Id);
        var color = (Color)ColorConverter.ConvertFromString(s_tileColors[Math.Abs(StableHash(m.Id)) % s_tileColors.Length]);
        TileBrush = new LinearGradientBrush(color, Color.Multiply(color, 0.72f) with { A = 255 }, 45);
        TileBrush.Freeze();
    }

    public string Id { get; }

    public string? Category { get; }

    public string Name { get; }

    public string Description { get; }

    public string Meta { get; }

    public IReadOnlyList<PermissionInfo> Permissions { get; }

    public string PermissionSummary => Permissions.Count == 0
        ? "Aucune autorisation demandée : fonctionne entièrement isolé."
        : "Demande : " + string.Join(", ", Permissions.Select(p => p.Title));

    public string Glyph { get; }

    public Brush TileBrush { get; }

    public virtual ImageSource? Icon => null;

    public virtual string InstancesText => string.Empty;

    public Visibility InstancesVisibility => InstancesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Libellé du bouton de la carte.</summary>
    public abstract string ActionText { get; }

    public virtual bool CanAct => true;

    public virtual Cursor? CardCursor => null;

    public virtual string? CardHint => null;

    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var q = query.Trim();
        return Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               Description.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               (Category?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
               Id.Contains(q, StringComparison.OrdinalIgnoreCase);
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
            _ when key.Contains("lumière") || key.Contains("light") => "\uEA80",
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

/// <summary>Widget installé, à ajouter au bureau.</summary>
public sealed class CatalogItem : WidgetCard
{
    public CatalogItem(WidgetPackage package, int instances)
        : base(package.Manifest, package.IsBuiltIn ? "intégré" : package.IsFromGallery ? "galerie" : "installé")
    {
        Package = package;
        Icon = WidgetIcons.Load(package);
        InstancesText = instances switch
        {
            0 => string.Empty,
            1 => "Déjà sur le bureau",
            _ => $"Déjà sur le bureau ({instances})",
        };
    }

    public WidgetPackage Package { get; }

    public override ImageSource? Icon { get; }

    public override string InstancesText { get; }

    public override string ActionText => "Ajouter";

    public override Cursor CardCursor => Cursors.SizeAll;

    public override string CardHint => "Glissez sur le bureau pour placer ce widget";
}

/// <summary>Widget de la galerie, à télécharger.</summary>
public sealed class GalleryItem : WidgetCard
{
    private readonly string? _installingId;

    /// <param name="installingId">Widget en cours d'installation : un seul à la fois.</param>
    public GalleryItem(GalleryWidget widget, string? installingId)
        : base(widget.Manifest, widget.Size < 1024 * 1024 ? $"{Math.Max(1, widget.Size / 1024)} Ko" : $"{widget.Size / (1024.0 * 1024):0.0} Mo")
    {
        Widget = widget;
        _installingId = installingId;
    }

    public GalleryWidget Widget { get; }

    public override string ActionText =>
        !Widget.IsSupported ? $"Nécessite Haayaa {Widget.Manifest.MinAppVersion}"
        : _installingId == Id ? "Installation…"
        : "Installer";

    public override bool CanAct => Widget.IsSupported && _installingId is null;
}

/// <summary>
/// Panneau « Ajouter un widget ». Onglet « Installés » : ajout en un clic ou par glisser-déposer d'une carte sur le bureau.
/// Onglet « Disponibles » : widgets de la galerie à télécharger.
/// </summary>
public partial class AddWidgetPanel : Window
{
    private readonly GalleryService _gallery;
    private List<CatalogItem> _items = new();
    private DisplayMonitor? _monitor;
    private CatalogItem? _pressed;
    private Point _pressPoint;

    public AddWidgetPanel(GalleryService gallery)
    {
        _gallery = gallery;
        InitializeComponent();
        _gallery.Changed += ApplyFilter;
        Closed += (_, _) => _gallery.Changed -= ApplyFilter;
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

    /// <summary>Widget de la galerie à télécharger puis à ajouter.</summary>
    public event Action<GalleryWidget>? DownloadRequested;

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

    private bool ShowsGallery => AvailableTab.IsChecked == true;

    /// <summary>Affiche l'onglet « Disponibles ».</summary>
    public void ShowAvailable() => AvailableTab.IsChecked = true;

    private void ApplyFilter()
    {
        var query = SearchBox.Text;
        var all = ShowsGallery
            ? _gallery.Available.Select(w => (WidgetCard)new GalleryItem(w, _gallery.InstallingId)).ToList()
            : _items.Cast<WidgetCard>().ToList();
        var visible = all.Where(i => i.Matches(query)).ToList();
        ItemsList.ItemsSource = visible;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        var message = visible.Count > 0 ? null
            : all.Count > 0 ? "Aucun widget ne correspond à la recherche."
            : ShowsGallery ? _gallery.Message
            : "Aucun widget installé.";
        EmptyText.Text = message;
        EmptyText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = ShowsGallery && _gallery.Error is not null ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = all.Count == 0 ? string.Empty
            : $"{all.Count} widget{(all.Count > 1 ? "s" : string.Empty)} {(ShowsGallery ? "à télécharger" : all.Count > 1 ? "installés" : "installé")}";
    }

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        HintText.Text = ShowsGallery
            ? "D'autres widgets, à installer seulement si vous en voulez."
            : "Cliquez sur « Ajouter » ou glissez une carte sur le bureau.";
        if (ShowsGallery)
        {
            _ = _gallery.LoadAsync();
        }

        ApplyFilter();
    }

    private void OnRetry(object sender, RoutedEventArgs e) => _ = _gallery.LoadAsync(again: true);

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        switch ((sender as FrameworkElement)?.Tag)
        {
            case CatalogItem item:
                AddRequested?.Invoke(item);
                break;
            case GalleryItem item:
                DownloadRequested?.Invoke(item.Widget);
                break;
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
