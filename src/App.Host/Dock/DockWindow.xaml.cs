using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Haayaa.Core.Settings;
using Haayaa.Host.UI;
using Haayaa.Native.Input;
using Haayaa.Native.Interop;
using Haayaa.Native.Shell;
using Haayaa.Native.Taskbar;

namespace Haayaa.Host.Dock;

/// <summary>Actions du dock déléguées au contrôleur.</summary>
public interface IDockActions
{
    void OpenStart();

    void ShowDesktop();

    void OpenClock();

    void Pin(DockItem item);

    void Unpin(DockItem item);

    /// <summary>Nouvel ordre des épingles.</summary>
    void ReorderPins(IReadOnlyList<ResolvedPin> order);

    /// <summary>Fichiers déposés sur le dock, à épingler à la position donnée.</summary>
    void PinFiles(IReadOnlyList<string> paths, int index);

    /// <summary>Complète le menu contextuel du dock (réglages, actions de l'application).</summary>
    void AddDockMenuItems(ContextMenu menu);
}

/// <summary>
/// Fenêtre du dock : dock flottant centré en bas de l'écran (avec effet de loupe) ou barre latérale gauche/droite.
/// Fenêtre transparente, toujours devant les autres, qui ne prend le focus que le temps d'un menu ou d'un panneau
/// (<see cref="DockPopups"/>).
/// </summary>
public partial class DockWindow : Window
{
    /// <summary>Agrandissement maximal de l'icône survolée.</summary>
    public const double MaxZoom = 1.3;

    /// <summary>Espace entre le dock et le bord de l'écran (DIP).</summary>
    public const double EdgeMargin = 8;

    private static readonly Brush s_hitBrush = CreateHitBrush();

    private readonly DockModel _model;
    private readonly IDockActions _actions;
    private readonly List<DockItemView> _views = new();
    private readonly DispatcherTimer _clockTimer = new();
    private readonly DockPopups _popups;
    private readonly DockStatusArea _status;
    private DockPosition _edge = DockPosition.Bottom;
    private double _iconSize = 44;
    private double _effectiveIcon = 44;
    private bool _magnify = true;
    private bool _showClock = true;
    private bool _hidden;
    private DockItemView? _pressed;
    private Point _pressPoint;
    private bool _dragging;
    private bool _dragRemove;
    private int _dropIndex = -1;

    public DockWindow(DockModel model, IDockActions actions)
    {
        InitializeComponent();
        _popups = new DockPopups(this);
        _status = new DockStatusArea(TrayPanel, StatusPanel, _popups);
        _status.SizeChanged += () => LayoutChanged?.Invoke();
        _model = model;
        _actions = actions;
        _model.Items.CollectionChanged += (_, _) => SyncViews();
        _model.Launched += item => FindView(item)?.Bounce();
        SourceInitialized += OnSourceInitialized;

        WireButton(StartButton, StartHover, () => _actions.OpenStart());
        WireButton(DesktopButton, DesktopHover, () => _actions.ShowDesktop());
        WireButton(ClockButton, ClockHover, () => _actions.OpenClock());

        Panel.MouseEnter += (_, _) => Root.Background = s_hitBrush;
        Root.MouseMove += OnRootMouseMove;
        Root.MouseLeave += (_, _) =>
        {
            ResetZoom(animate: true);
            Root.Background = Brushes.Transparent;
        };
        Panel.MouseRightButtonUp += (_, e) =>
        {
            ShowDockMenu();
            e.Handled = true;
        };
        Panel.DragOver += OnDragOver;
        Panel.DragLeave += (_, _) => HideInsertMarker();
        Panel.Drop += OnDrop;

        _clockTimer.Tick += (_, _) => UpdateClock();
        UiTheme.Changed += ApplyTheme;
        Closed += (_, _) =>
        {
            UiTheme.Changed -= ApplyTheme;
            _clockTimer.Stop();
            _status.Dispose();
            foreach (var v in _views)
            {
                v.Detach();
            }
        };

        ApplyTheme();
        ApplyLayout();
        SyncViews();
        UpdateClock();
    }

    /// <summary>Message Win32 reçu par la fenêtre (rappels de la barre d'application).</summary>
    public event Action<uint, IntPtr, IntPtr>? WindowMessage;

    /// <summary>La taille souhaitée a changé (éléments ajoutés ou retirés).</summary>
    public event Action? LayoutChanged;

    public DockPosition Edge => _edge;

    public bool IsHiddenState => _hidden;

    /// <summary>Vrai pendant une interaction (menu ou panneau ouvert, appui, glisser) : ne pas masquer le dock.</summary>
    public bool IsBusy => _popups.IsOpen || _pressed is not null || _dragging;

    /// <summary>Taille d'icône effectivement utilisée (réduite si la place manque).</summary>
    public double EffectiveIconSize => _effectiveIcon;

    private bool Horizontal => _edge == DockPosition.Bottom;

    /// <summary>Marge au-dessus du panneau pour les icônes agrandies (dock flottant).</summary>
    private double Headroom => _magnify ? Math.Ceiling(_effectiveIcon * (MaxZoom - 1)) + 6 : 2;

    /// <summary>Marge latérale pour les icônes agrandies aux extrémités.</summary>
    private double SideRoom => _magnify ? Math.Ceiling(_effectiveIcon * (MaxZoom - 1) / 2) + 4 : 0;

    /// <summary>Applique la configuration (bord, taille des icônes, loupe, horloge).</summary>
    public void Configure(DockPosition edge, double iconSize, bool magnify, bool showClock)
    {
        _edge = edge;
        _iconSize = iconSize;
        _effectiveIcon = iconSize;
        _magnify = magnify && edge == DockPosition.Bottom;
        _showClock = showClock;
        _hidden = false;
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Slide.X = 0;
        Slide.Y = 0;
        ApplyLayout();
        UpdateClock();
    }

    /// <summary>Indicateurs de la zone d'état : réseau, son et batterie, et icônes des applications (null : aucune).</summary>
    public void SetStatusSources(bool showSystem, NotificationAreaHost? tray) => _status.SetSources(showSystem, tray);

    /// <summary>Menu de l'icône de Haayaa dans la zone de notification du dock.</summary>
    public Func<ContextMenu?>? OwnTrayMenuFactory
    {
        get => _status.OwnMenuFactory;
        set => _status.OwnMenuFactory = value;
    }

    /// <summary>Images des panneaux de la zone d'état (diagnostic).</summary>
    public void CaptureFlyouts(string basePath) => _status.CaptureFlyouts(basePath);

    /// <summary>
    /// Calcule la taille de la fenêtre (DIP). <paramref name="availableLength"/> : place disponible le long du bord
    /// (largeur pour le dock, hauteur pour une barre). Les icônes sont réduites si le contenu ne tient pas.
    /// </summary>
    public Size ComputeWindowSize(double availableLength)
    {
        _effectiveIcon = _iconSize;
        ApplyLayout();
        for (var i = 0; i < 5; i++)
        {
            var length = MeasureLength();
            if (length <= availableLength || _effectiveIcon <= 20)
            {
                break;
            }

            var cells = Math.Max(1, _views.Count(v => !v.IsSeparator) + 2);
            _effectiveIcon = Math.Max(20, Math.Floor(_effectiveIcon - (length - availableLength) / cells) - 1);
            ApplyLayout();
        }

        // DesiredSize inclut la marge du panneau (espace avec le bord de l'écran).
        Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var p = Panel.DesiredSize;
        return Horizontal
            ? new Size(Math.Ceiling(p.Width + 2 * SideRoom), Math.Ceiling(Headroom + p.Height))
            : new Size(Math.Ceiling(p.Width), availableLength);
    }

    /// <summary>Épaisseur à réserver contre le bord de l'écran (DIP) : panneau et sa marge, sans la place des icônes agrandies.</summary>
    public double ReservedThickness
    {
        get
        {
            Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var p = Panel.DesiredSize;
            return Math.Ceiling((Horizontal ? p.Height : p.Width) + 2);
        }
    }

    /// <summary>Rectangle du panneau à l'écran (pixels physiques), pour le masquage automatique.</summary>
    public RECT PanelScreenRect
    {
        get
        {
            if (PresentationSource.FromVisual(Panel) is null || Panel.ActualWidth <= 0)
            {
                return default;
            }

            var tl = Panel.PointToScreen(new Point(0, 0));
            var br = Panel.PointToScreen(new Point(Panel.ActualWidth, Panel.ActualHeight));
            return new RECT((int)tl.X, (int)tl.Y, (int)br.X, (int)br.Y);
        }
    }

    /// <summary>Masque (glisse hors de l'écran) ou réaffiche le dock.</summary>
    public void SetHidden(bool hidden, bool animate = true)
    {
        if (_hidden == hidden)
        {
            return;
        }

        _hidden = hidden;
        if (hidden)
        {
            ResetZoom(animate: false);
            Root.Background = Brushes.Transparent;
        }

        var horizontal = Horizontal;
        var distance = horizontal
            ? Panel.ActualHeight + EdgeMargin + 4
            : (Panel.ActualWidth + EdgeMargin + 4) * (_edge == DockPosition.Left ? -1 : 1);
        var anim = new DoubleAnimation(hidden ? distance : 0, TimeSpan.FromMilliseconds(animate ? (hidden ? 220 : 160) : 0))
        {
            EasingFunction = new CubicEase { EasingMode = hidden ? EasingMode.EaseIn : EasingMode.EaseOut },
        };
        Slide.BeginAnimation(horizontal ? TranslateTransform.YProperty : TranslateTransform.XProperty, anim);
    }

    /// <summary>Image du dock tel qu'affiché (même s'il est masqué), à la résolution de l'écran.</summary>
    public BitmapSource RenderSnapshot()
    {
        var x = Slide.X;
        var y = Slide.Y;
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Slide.X = 0;
        Slide.Y = 0;
        Root.UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(Root.ActualWidth * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(Root.ActualHeight * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(Root);
        bmp.Freeze();

        Slide.X = x;
        Slide.Y = y;
        return bmp;
    }

    // ------------------------------------------------------------------ Mise en page

    private void ApplyLayout()
    {
        var icon = _effectiveIcon;
        var horizontal = Horizontal;
        var cellW = horizontal ? icon + 12 : icon + 20;
        var cellH = horizontal ? icon + 14 : icon + 12;

        DockPanel.SetDock(StartButton, horizontal ? System.Windows.Controls.Dock.Left : System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(StartSeparator, horizontal ? System.Windows.Controls.Dock.Left : System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(SystemPanel, horizontal ? System.Windows.Controls.Dock.Right : System.Windows.Controls.Dock.Bottom);
        DockPanel.SetDock(SystemSeparator, horizontal ? System.Windows.Controls.Dock.Right : System.Windows.Controls.Dock.Bottom);
        SystemPanel.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        AppsPanel.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        AppsPanel.VerticalAlignment = horizontal ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        AppsPanel.HorizontalAlignment = horizontal ? HorizontalAlignment.Left : HorizontalAlignment.Center;

        StartButton.Width = cellW;
        StartButton.Height = cellH;
        StartLogo.Width = StartLogo.Height = Math.Round(icon * 0.5);
        StartHover.Margin = horizontal ? new Thickness(1, 0, 1, 2) : new Thickness(3, 1, 3, 1);

        DesktopButton.Width = horizontal ? Math.Round(icon * 0.8) + 8 : cellW;
        DesktopButton.Height = horizontal ? cellH : Math.Round(icon * 0.8) + 8;
        DesktopGlyph.FontSize = Math.Round(icon * 0.4);
        DesktopHover.Margin = horizontal ? new Thickness(1, 0, 1, 2) : new Thickness(3, 1, 3, 1);

        ClockButton.Visibility = _showClock ? Visibility.Visible : Visibility.Collapsed;
        ClockButton.Width = horizontal ? double.NaN : cellW;
        ClockButton.Height = horizontal ? cellH : double.NaN;
        ClockButton.MinHeight = horizontal ? 0 : icon;
        ClockTime.FontSize = Math.Clamp(Math.Round(icon * 0.31), 12, 18);
        ClockDate.FontSize = Math.Max(10, ClockTime.FontSize - 2.5);
        ClockHover.Margin = horizontal ? new Thickness(1, 0, 1, 2) : new Thickness(3, 1, 3, 1);
        _status.ApplyLayout(_edge, icon, cellW, cellH, horizontal ? new Thickness(1, 0, 1, 2) : new Thickness(3, 1, 3, 1));

        foreach (var sep in new[] { StartSeparator, SystemSeparator })
        {
            sep.Width = horizontal ? 1 : Math.Round(icon * 0.62);
            sep.Height = horizontal ? Math.Round(icon * 0.62) : 1;
            sep.Margin = horizontal ? new Thickness(6, 0, 6, 4) : new Thickness(0, 6, 0, 6);
            sep.VerticalAlignment = VerticalAlignment.Center;
            sep.HorizontalAlignment = HorizontalAlignment.Center;
        }

        if (horizontal)
        {
            Panel.HorizontalAlignment = HorizontalAlignment.Center;
            Panel.VerticalAlignment = VerticalAlignment.Bottom;
            Panel.Margin = new Thickness(0, 0, 0, EdgeMargin);
            Panel.Padding = new Thickness(6, 4, 6, 2);
            Panel.CornerRadius = new CornerRadius(Math.Round(icon * 0.36) + 6);
        }
        else
        {
            Panel.HorizontalAlignment = HorizontalAlignment.Stretch;
            Panel.VerticalAlignment = VerticalAlignment.Stretch;
            Panel.Margin = _edge == DockPosition.Left
                ? new Thickness(EdgeMargin, EdgeMargin, 0, EdgeMargin)
                : new Thickness(0, EdgeMargin, EdgeMargin, EdgeMargin);
            Panel.Padding = new Thickness(4, 8, 4, 8);
            Panel.CornerRadius = new CornerRadius(16);
        }

        foreach (var v in _views)
        {
            v.ApplyLayout(_edge, icon, hoverHighlight: !_magnify);
        }

        UpdateClock();
    }

    private double MeasureLength()
    {
        Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var p = Panel.DesiredSize;
        return Horizontal ? p.Width + 2 * SideRoom : p.Height;
    }

    private void ApplyTheme()
    {
        var dark = UiTheme.IsDark;
        Panel.Background = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0xE0, 0x1B, 0x1D, 0x26) : Color.FromArgb(0xEB, 0xF7, 0xF8, 0xFB)));
        Panel.BorderBrush = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x10, 0x14, 0x20)));
    }

    private void SyncViews()
    {
        var existing = _views.ToDictionary(v => v.Item);
        var views = new List<DockItemView>(_model.Items.Count);
        foreach (var item in _model.Items)
        {
            if (!existing.Remove(item, out var view))
            {
                view = CreateView(item);
            }

            views.Add(view);
        }

        foreach (var stale in existing.Values)
        {
            stale.Detach();
        }

        _views.Clear();
        _views.AddRange(views);
        AppsPanel.Children.Clear();
        foreach (var v in _views)
        {
            v.ApplyLayout(_edge, _effectiveIcon, hoverHighlight: !_magnify);
            AppsPanel.Children.Add(v);
        }

        LayoutChanged?.Invoke();
    }

    private DockItemView CreateView(DockItem item)
    {
        var v = new DockItemView(item);
        if (v.IsSeparator)
        {
            return v;
        }

        v.MouseEnter += (_, _) => v.SetHover(true);
        v.MouseLeave += (_, _) => v.SetHover(false);
        v.MouseLeftButtonDown += OnItemDown;
        v.MouseMove += OnItemMove;
        v.MouseLeftButtonUp += OnItemUp;
        v.LostMouseCapture += (_, _) =>
        {
            if (ReferenceEquals(_pressed, v) && !_dragging)
            {
                v.Press(false);
                _pressed = null;
            }
        };
        v.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                _model.Launch(item);
                e.Handled = true;
            }
        };
        v.MouseRightButtonUp += (_, e) =>
        {
            ShowItemMenu(v);
            e.Handled = true;
        };
        return v;
    }

    private DockItemView? FindView(DockItem item) => _views.FirstOrDefault(v => ReferenceEquals(v.Item, item));

    // ------------------------------------------------------------------ Loupe

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (!_magnify || _dragging || _hidden)
        {
            return;
        }

        var p = e.GetPosition(AppsPanel);
        foreach (var v in _views)
        {
            if (v.IsSeparator || v.ActualWidth <= 0)
            {
                continue;
            }

            var center = v.TranslatePoint(new Point(v.ActualWidth / 2, 0), AppsPanel).X;
            var d = Math.Abs(p.X - center) / v.ActualWidth;
            var scale = d >= 2 ? 1.0 : 1 + (MaxZoom - 1) * (Math.Cos(d / 2 * Math.PI) + 1) / 2;
            v.SetZoom(scale, animate: false);
        }
    }

    private void ResetZoom(bool animate)
    {
        foreach (var v in _views)
        {
            v.SetZoom(1, animate);
        }
    }

    // ------------------------------------------------------------------ Clic, glisser pour réordonner

    private void OnItemDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DockItemView v)
        {
            return;
        }

        _pressed = v;
        _pressPoint = e.GetPosition(AppsPanel);
        _dragging = false;
        v.Press(true);
        v.CaptureMouse();
        e.Handled = true;
    }

    private void OnItemMove(object sender, MouseEventArgs e)
    {
        if (_pressed is null || !ReferenceEquals(sender, _pressed) || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var p = e.GetPosition(AppsPanel);
        var delta = p - _pressPoint;
        if (!_dragging)
        {
            if (delta.Length < 6 || !_pressed.Item.IsPinned)
            {
                return;
            }

            _dragging = true;
            _pressed.Press(false);
            ResetZoom(animate: true);
            System.Windows.Controls.Panel.SetZIndex(_pressed, 10);
        }

        var horizontal = Horizontal;
        var outward = horizontal ? -delta.Y : _edge == DockPosition.Left ? delta.X : -delta.X;
        _pressed.DragOffset.X = horizontal ? delta.X : delta.X;
        _pressed.DragOffset.Y = horizontal ? delta.Y : delta.Y;
        _dragRemove = outward > 70;
        _pressed.Opacity = _dragRemove ? 0.35 : 0.9;
        _dropIndex = _dragRemove ? -1 : ComputePinDropIndex(p, _pressed);
        ShowInsertMarker(_dropIndex, _pressed);
    }

    private void OnItemUp(object sender, MouseButtonEventArgs e)
    {
        var v = _pressed;
        if (v is null || !ReferenceEquals(sender, v))
        {
            return;
        }

        var wasDragging = _dragging;
        _pressed = null;
        _dragging = false;
        v.ReleaseMouseCapture();
        v.Press(false);
        e.Handled = true;

        if (wasDragging)
        {
            v.DragOffset.X = 0;
            v.DragOffset.Y = 0;
            v.Opacity = 1;
            System.Windows.Controls.Panel.SetZIndex(v, 0);
            HideInsertMarker();
            if (_dragRemove)
            {
                _actions.Unpin(v.Item);
            }
            else if (_dropIndex >= 0 && v.Item.Pin is { } moved)
            {
                var order = _model.Pins.Where(pin => !ReferenceEquals(pin, moved)).ToList();
                order.Insert(Math.Min(_dropIndex, order.Count), moved);
                _actions.ReorderPins(order);
            }

            _dragRemove = false;
            _dropIndex = -1;
            return;
        }

        var position = e.GetPosition(v);
        if (position.X >= 0 && position.Y >= 0 && position.X <= v.ActualWidth && position.Y <= v.ActualHeight)
        {
            _model.Click(v.Item, newInstance: InputState.IsShiftDown());
        }
    }

    /// <summary>Position d'insertion parmi les épingles (sans compter l'élément déplacé).</summary>
    private int ComputePinDropIndex(Point p, DockItemView? dragged)
    {
        var pinned = _views.Where(v => v.Item.IsPinned && !ReferenceEquals(v, dragged)).ToList();
        var index = 0;
        foreach (var v in pinned)
        {
            var center = v.TranslatePoint(new Point(v.ActualWidth / 2, v.ActualHeight / 2), AppsPanel);
            if ((Horizontal ? center.X : center.Y) < (Horizontal ? p.X : p.Y))
            {
                index++;
            }
        }

        return index;
    }

    private void ShowInsertMarker(int index, DockItemView? dragged)
    {
        if (index < 0)
        {
            HideInsertMarker();
            return;
        }

        var pinned = _views.Where(v => v.Item.IsPinned && !ReferenceEquals(v, dragged)).ToList();
        double pos;
        if (pinned.Count == 0)
        {
            pos = 0;
        }
        else if (index < pinned.Count)
        {
            var origin = pinned[index].TranslatePoint(new Point(0, 0), AppsPanel);
            pos = Horizontal ? origin.X : origin.Y;
        }
        else
        {
            var last = pinned[^1];
            var origin = last.TranslatePoint(new Point(last.ActualWidth, last.ActualHeight), AppsPanel);
            pos = Horizontal ? origin.X : origin.Y;
        }

        var icon = _effectiveIcon;
        InsertMarker.Width = Horizontal ? 3 : icon;
        InsertMarker.Height = Horizontal ? icon : 3;
        Canvas.SetLeft(InsertMarker, Horizontal ? pos - 1.5 : (AppsPanel.ActualWidth - icon) / 2);
        Canvas.SetTop(InsertMarker, Horizontal ? 3 : pos - 1.5);
        InsertMarker.Visibility = Visibility.Visible;
    }

    private void HideInsertMarker() => InsertMarker.Visibility = Visibility.Collapsed;

    // ------------------------------------------------------------------ Dépôt de fichiers (épingler)

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(DockApps.IsPinnableFile))
        {
            e.Effects = DragDropEffects.Link;
            _dropIndex = ComputePinDropIndex(e.GetPosition(AppsPanel), null);
            ShowInsertMarker(_dropIndex, null);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        HideInsertMarker();
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var pinnable = files.Where(DockApps.IsPinnableFile).ToList();
            if (pinnable.Count > 0)
            {
                _actions.PinFiles(pinnable, Math.Max(0, _dropIndex));
            }
        }

        _dropIndex = -1;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ Menus

    private void ShowItemMenu(DockItemView view)
    {
        var item = view.Item;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = item.Name, IsEnabled = false, FontWeight = FontWeights.SemiBold });
        if (item.WindowCount > 1)
        {
            foreach (var w in item.Windows)
            {
                var title = string.IsNullOrWhiteSpace(w.Title) ? item.Name : w.Title;
                AddItem(menu, title.Length > 60 ? title[..57] + "…" : title, "\uE7C4", () => TaskbarWindows.Activate(w.Handle));
            }
        }

        menu.Items.Add(new Separator());
        AddItem(menu, item.IsRunning ? "Nouvelle fenêtre" : "Ouvrir", item.IsRunning ? "\uE710" : "\uE8A7", () => _model.Launch(item));
        if (item.IsPinned)
        {
            AddItem(menu, "Désépingler du dock", "\uE77A", () => _actions.Unpin(item));
        }
        else
        {
            AddItem(menu, "Épingler au dock", "\uE718", () => _actions.Pin(item));
        }

        if (item.IsRunning)
        {
            AddItem(menu, item.WindowCount > 1 ? $"Fermer les {item.WindowCount} fenêtres" : "Fermer la fenêtre", "\uE711", () =>
            {
                // D'abord le premier plan : une question de l'application (« Enregistrer ? ») doit s'ouvrir devant.
                _popups.GiveBackForeground();
                _model.CloseAll(item);
            });
        }

        Open(menu, view);
    }

    private void ShowDockMenu()
    {
        var menu = new ContextMenu();
        _actions.AddDockMenuItems(menu);
        Open(menu, Panel);
    }

    private void Open(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = _edge switch
        {
            DockPosition.Left => PlacementMode.Right,
            DockPosition.Right => PlacementMode.Left,
            _ => PlacementMode.Top,
        };
        _popups.Open(menu);
    }

    /// <summary>Ajoute une entrée de menu (icône = glyphe de la police d'icônes).</summary>
    public static MenuItem AddItem(ItemsControl menu, string header, string glyph, Action action, bool? isChecked = null)
    {
        var item = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph } };
        if (isChecked is not null)
        {
            item.IsCheckable = true;
            item.IsChecked = isChecked.Value;
        }

        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    // ------------------------------------------------------------------ Boutons fixes, horloge

    private static void WireButton(Grid button, Border hover, Action click)
    {
        button.MouseEnter += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        button.MouseLeave += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        button.MouseLeftButtonUp += (_, e) =>
        {
            click();
            e.Handled = true;
        };
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        ClockTime.Text = now.ToString("t", culture);
        var dayFirst = culture.DateTimeFormat.ShortDatePattern.TrimStart().StartsWith("d", StringComparison.OrdinalIgnoreCase);
        ClockDate.Text = Horizontal ? now.ToString("d", culture) : now.ToString(dayFirst ? "dd/MM" : "MM/dd", culture);
        ClockButton.ToolTip = culture.TextInfo.ToTitleCase(now.ToString("D", culture));
        _clockTimer.Stop();
        _clockTimer.Interval = TimeSpan.FromSeconds(60 - now.Second) + TimeSpan.FromMilliseconds(50);
        _clockTimer.Start();
    }

    // ------------------------------------------------------------------ Fenêtre Win32

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)User32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        User32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)Win32.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        }

        if (msg == (int)Win32.WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == Win32.SC_CLOSE)
        {
            // Alt+F4 pendant qu'un menu ou un panneau est ouvert : il se ferme, et le dock reste.
            _popups.Close();
            handled = true;
            return IntPtr.Zero;
        }

        WindowMessage?.Invoke((uint)msg, wParam, lParam);
        return IntPtr.Zero;
    }

    private static Brush CreateHitBrush()
    {
        // Presque transparent mais « touchable » : la fenêtre reçoit la souris au-dessus du panneau (icônes agrandies).
        var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    private static T Freeze<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
