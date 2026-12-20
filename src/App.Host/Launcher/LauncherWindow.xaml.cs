using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Launcher;
using Haayaa.Host.Dock;
using Haayaa.Host.UI;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;
using Haayaa.Native.Shell;

namespace Haayaa.Host.Launcher;

/// <summary>
/// Fenêtre du lanceur, centrée sur l'écran : recherche, onglet « Accueil » (épingles et groupes modifiables :
/// glisser-déposer, renommage, suppression) et onglet « Toutes les applications » (ordre alphabétique, saut par lettre).
/// Se ferme dès qu'elle perd le focus, comme le menu Démarrer.
/// </summary>
public partial class LauncherWindow : Window
{
    private const double TileWidth = 104;
    private const double TileHeight = 106;
    private const double TileIcon = 44;
    private const double ListCellWidth = 228;
    private const double ListIcon = 28;
    private const string DragFormat = "Haayaa.LauncherApp";

    private readonly LauncherService _service;
    private readonly DispatcherTimer _confirmTimer;
    private readonly Dictionary<string, FrameworkElement> _letterHeaders = new();
    private double _scale = 1;
    private bool _acrylic;
    private bool _allowClose;
    private bool _dragging;

    // Élément glissé : gardé ici, le presse-papiers OLE ne transporte qu'un marqueur (aucune sérialisation d'objet).
    private DragPayload? _dragPayload;
    private bool _showing;
    private bool _rebuilding;
    private bool _rebuildPending;
    private bool _letterPicker;
    private string? _renamingGroup;
    private string? _confirmDeleteGroup;
    private FrameworkElement? _pressedTile;
    private Point _pressPoint;
    private Border? _dropMarker;
    private InstalledApp? _firstResult;

    public LauncherWindow(LauncherService service)
    {
        InitializeComponent();
        _service = service;
        _confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _confirmTimer.Tick += (_, _) =>
        {
            _confirmTimer.Stop();
            _confirmDeleteGroup = null;
            Rebuild(keepScroll: true);
        };

        SourceInitialized += OnSourceInitialized;
        Activated += (_, _) => Log.Debug("[lanceur] activée");
        Deactivated += (_, _) =>
        {
            Log.Debug((_showing ? "[lanceur] désactivée pendant l'ouverture (ignoré)" : "[lanceur] désactivée") + " ; premier plan : " + DescribeForeground());
            // Pendant l'ouverture, Windows peut désactiver brièvement la fenêtre (passage au premier plan) : ignoré.
            if (!_dragging && !_showing)
            {
                HideLauncher();
            }
        };
        Closing += (_, e) =>
        {
            // Alt+F4 : masquée, pas détruite (réouverture instantanée). Une fenêtre déjà masquée se ferme normalement.
            if (!_allowClose && IsVisible)
            {
                e.Cancel = true;
                HideLauncher();
            }
        };
        PreviewKeyDown += OnPreviewKeyDown;
        SearchText.TextChanged += (_, _) =>
        {
            SearchHint.Visibility = SearchText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _letterPicker = false;
            Rebuild();
        };
        HomeTab.Checked += (_, _) => SwitchTab();
        AllTab.Checked += (_, _) => SwitchTab();
        NewGroupButton.Click += (_, _) => CreateGroup(null, null);
        NewGroupButton.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        NewGroupButton.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragFormat) && _dragPayload is { } payload)
            {
                CreateGroup(payload.AppId, payload.GroupId ?? string.Empty);
            }

            e.Handled = true;
        };
        WindowsStartButton.Click += (_, _) => _service.OpenWindowsStart();
        SettingsButton.Click += (_, _) => _service.Open("ms-settings:");
        ExplorerButton.Click += (_, _) => _service.Open(DockApps.AppsFolderPrefix + "Microsoft.Windows.Explorer");
        PowerButton.Click += (_, _) => ShowPowerMenu();

        _service.AppsChanged += OnAppsChanged;
        _service.LayoutChanged += OnLayoutChanged;
        UiTheme.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            _service.AppsChanged -= OnAppsChanged;
            _service.LayoutChanged -= OnLayoutChanged;
            UiTheme.Changed -= OnThemeChanged;
            _confirmTimer.Stop();
        };
    }

    /// <summary>Le lanceur vient d'être masqué.</summary>
    public event Action? Hidden;

    /// <summary>Affiche le lanceur au centre de l'écran où se trouve le pointeur, recherche vide, sur l'accueil.</summary>
    public void ShowLauncher()
    {
        PlaceOnScreen();
        _renamingGroup = null;
        _confirmDeleteGroup = null;
        _letterPicker = false;
        SearchText.Text = string.Empty;
        HomeTab.IsChecked = true;
        Rebuild();
        Scroller.ScrollToTop();
        _showing = true;
        if (!IsVisible)
        {
            Show();
        }

        Activate();
        BringToForeground();
        SearchText.Focus();
        Keyboard.Focus(SearchText);
        Dispatcher.BeginInvoke(() =>
        {
            _showing = false;
            Log.Debug($"[lanceur] ouvert (actif={IsActive}) ; premier plan : {DescribeForeground()}");
            if (IsVisible && !IsActive)
            {
                // Désactivée pendant l'ouverture : réactivée (sinon elle ne se fermerait plus en cliquant ailleurs).
                Activate();
                Keyboard.Focus(SearchText);
                if (!IsActive)
                {
                    Log.Warn("[lanceur] fenêtre ouverte sans le focus");
                }
            }
        }, DispatcherPriority.Background);

        // Apparition : léger zoom et fondu du contenu (le fond acrylique est dessiné par Windows).
        var duration = TimeSpan.FromMilliseconds(160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Surface.RenderTransformOrigin = new Point(0.5, 0.5);
        Surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, duration) { EasingFunction = ease });
    }

    public void HideLauncher()
    {
        if (!IsVisible)
        {
            return;
        }

        _confirmTimer.Stop();
        Hide();
        Hidden?.Invoke();
    }

    /// <summary>Fermeture définitive (arrêt de l'application).</summary>
    public new void Close()
    {
        _allowClose = true;
        base.Close();
    }

    /// <summary>État de la fenêtre (diagnostic) : visibilité, premier plan, position en pixels physiques, fond, focus.</summary>
    public string Describe()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var focus = SearchText.IsKeyboardFocused ? "recherche" : Keyboard.FocusedElement?.GetType().Name ?? "aucun";
        return $"visible={IsVisible} active={IsActive} premier-plan={hwnd != IntPtr.Zero && User32.GetForegroundWindow() == hwnd} " +
               $"position={WindowPositioning.GetPhysicalRect(this)} fond={(_acrylic ? "acrylique" : "opaque")} focus={focus} " +
               $"onglet={(HomeTab.IsChecked == true ? "accueil" : "toutes")} éléments={ContentHost.Children.Count}";
    }

    private static string DescribeForeground()
    {
        var fg = User32.GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            return "aucune fenêtre";
        }

        User32.GetWindowThreadProcessId(fg, out var pid);
        var exe = Path.GetFileName(Kernel32.GetProcessImagePath(pid) ?? "?");
        return $"0x{fg.ToInt64():X} {User32.GetClassNameOf(fg)} ({exe}{(pid == Environment.ProcessId ? ", Haayaa" : string.Empty)})";
    }

    /// <summary>
    /// Le lanceur doit prendre le focus clavier (recherche) et se fermer quand il le perd. Ouvert par un clic sur le dock,
    /// Windows l'autorise ; sinon (raccourci, autre processus au premier plan), rattachement momentané au fil d'entrée
    /// de la fenêtre au premier plan.
    /// </summary>
    private void BringToForeground()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var foreground = User32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || foreground == hwnd)
        {
            return;
        }

        var current = Kernel32.GetCurrentThreadId();
        var other = foreground == IntPtr.Zero ? 0 : User32.GetWindowThreadProcessId(foreground, out _);
        var attached = other != 0 && other != current && User32.AttachThreadInput(current, other, true);
        try
        {
            User32.BringWindowToTop(hwnd);
            User32.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                User32.AttachThreadInput(current, other, false);
            }
        }

        if (User32.GetForegroundWindow() != hwnd)
        {
            Log.Warn("[lanceur] premier plan refusé par Windows");
        }
    }

    /// <summary>Fenêtre créée et contenu construit sans l'afficher (icônes chargées en arrière-plan).</summary>
    public void Prepare()
    {
        PlaceOnScreen();
        Rebuild();
    }

    /// <summary>Prépare un rendu hors écran (diagnostic --render-ui) : onglet, recherche, échelle des icônes.</summary>
    public void PrepareSnapshot(bool allApps, string? query, double scale)
    {
        _scale = scale;
        (allApps ? AllTab : HomeTab).IsChecked = true;
        SearchText.Text = query ?? string.Empty;
        Rebuild();
    }

    // ------------------------------------------------------------------ Fenêtre

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)User32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        User32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex | Win32.WS_EX_TOOLWINDOW)); // pas dans Alt+Tab
        WindowTheme.Apply(this);
        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target })
        {
            target.BackgroundColor = Colors.Transparent;
        }

        var backdrop = Dwmapi.DWMSBT_TRANSIENTWINDOW;
        _acrylic = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
        ApplySurface();
        Log.Info($"[lanceur] fenêtre créée (fond {(_acrylic ? "acrylique" : "opaque")})");
    }

    private void OnThemeChanged()
    {
        WindowTheme.Apply(this);
        ApplySurface();
        Rebuild(keepScroll: true);
    }

    private void ApplySurface()
    {
        // Sans fond acrylique (Windows trop ancien) : fond opaque du thème.
        if (_acrylic)
        {
            Surface.Background = Brushes.Transparent;
        }
        else
        {
            Surface.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        }
    }

    private void PlaceOnScreen()
    {
        var monitors = DisplayMonitors.GetAll();
        var mon = (User32.GetCursorPos(out var p) ? DisplayMonitors.FromPoint(monitors, p) : null) ??
                  monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        if (mon is null)
        {
            return;
        }

        _scale = mon.Scale;
        var wa = mon.WorkArea;
        var widthDip = Math.Min(1000, wa.Width / mon.Scale * 0.74);
        var heightDip = Math.Min(720, wa.Height / mon.Scale * 0.84);
        var w = (int)Math.Round(widthDip * mon.Scale);
        var h = (int)Math.Round(heightDip * mon.Scale);
        var x = wa.Left + (wa.Width - w) / 2;
        var y = wa.Top + (wa.Height - h) / 2;

        // Taille WPF alignée (sinon réappliquée à l'affichage) ; position et taille posées en pixels physiques.
        Width = widthDip;
        Height = heightDip;
        WindowPositioning.SetPhysicalBounds(this, x, y, w, h);
        var r = WindowPositioning.GetPhysicalRect(this);
        if (r.Left != x || r.Top != y || r.Width != w || r.Height != h)
        {
            // Passage sur un écran d'une autre échelle : Windows a redimensionné la fenêtre, taille reposée.
            WindowPositioning.SetPhysicalBounds(this, x, y, w, h);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (_renamingGroup is not null)
                {
                    _renamingGroup = null;
                    Rebuild(keepScroll: true);
                }
                else if (_letterPicker)
                {
                    _letterPicker = false;
                    Rebuild();
                }
                else if (SearchText.Text.Length > 0)
                {
                    SearchText.Text = string.Empty;
                }
                else
                {
                    HideLauncher();
                }

                break;
            case Key.Enter when _renamingGroup is null && SearchText.Text.Trim().Length > 0 && _firstResult is { } first:
                e.Handled = true;
                _service.Launch(first);
                break;
        }
    }

    private void SwitchTab()
    {
        _letterPicker = false;
        _renamingGroup = null;
        if (SearchText.Text.Length > 0)
        {
            SearchText.Text = string.Empty; // reconstruit la vue
        }
        else
        {
            Rebuild();
        }

        Scroller.ScrollToTop();
    }

    // Fenêtre masquée : reconstruite à sa prochaine ouverture.
    private void OnAppsChanged()
    {
        if (IsVisible)
        {
            Rebuild(keepScroll: true);
        }
    }

    private void OnLayoutChanged()
    {
        if (!_dragging && IsVisible)
        {
            Rebuild(keepScroll: true);
        }
    }

    // ------------------------------------------------------------------ Contenu

    private void Rebuild(bool keepScroll = false)
    {
        // Pas de reconstruction imbriquée (ex. renommage validé par la perte du focus pendant qu'on vide la vue) :
        // elle est reportée juste après.
        if (_rebuilding)
        {
            _rebuildPending = true;
            return;
        }

        _rebuilding = true;
        try
        {
            RebuildCore(keepScroll);
        }
        finally
        {
            _rebuilding = false;
        }

        if (_rebuildPending)
        {
            _rebuildPending = false;
            Dispatcher.BeginInvoke(() => Rebuild(keepScroll: true), DispatcherPriority.Background);
        }
    }

    private void RebuildCore(bool keepScroll)
    {
        var offset = Scroller.VerticalOffset;
        ContentHost.Children.Clear();
        _letterHeaders.Clear();
        _firstResult = null;
        _dropMarker = null;
        var query = SearchText.Text.Trim();
        var home = HomeTab.IsChecked == true;
        NewGroupButton.Visibility = query.Length == 0 && home ? Visibility.Visible : Visibility.Collapsed;

        if (!_service.AppsLoaded)
        {
            ContentHost.Children.Add(Message("Chargement des applications…"));
        }
        else if (query.Length > 0)
        {
            BuildResults(query);
        }
        else if (!home)
        {
            if (_letterPicker)
            {
                BuildLetterPicker();
            }
            else
            {
                BuildAllApps();
            }
        }
        else
        {
            BuildHome();
        }

        if (keepScroll)
        {
            Dispatcher.BeginInvoke(() => Scroller.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        }
    }

    private void BuildHome()
    {
        var layout = _service.Layout;
        ContentHost.Children.Add(SectionTitle("Épinglées", margin: new Thickness(4, 2, 4, 6)));
        ContentHost.Children.Add(TilesPanel(Resolve(layout.Pinned), string.Empty,
            "Aucune application épinglée. Clic droit sur une application › « Épingler à l'accueil », ou glissez-la ici."));

        foreach (var group in layout.Groups)
        {
            ContentHost.Children.Add(GroupHeader(group));
            ContentHost.Children.Add(TilesPanel(Resolve(group.Apps), group.Id,
                "Groupe vide : glissez des applications ici, ou clic droit sur une application › « Ajouter à un groupe »."));
        }

        if (layout.Groups.Count == 0)
        {
            ContentHost.Children.Add(Message("Créez des groupes pour ranger vos applications : bouton « Nouveau groupe » ci-dessus.",
                new Thickness(4, 20, 4, 0)));
        }
    }

    private void BuildAllApps()
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        var groups = _service.Apps
            .GroupBy(a => AppNames.IndexLetter(a.Name))
            .OrderBy(g => g.Key == "#" ? string.Empty : g.Key, StringComparer.Ordinal);
        foreach (var letter in groups)
        {
            var header = LetterHeader(letter.Key);
            _letterHeaders[letter.Key] = header;
            ContentHost.Children.Add(header);
            var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var app in letter.OrderBy(a => a.Name, comparer))
            {
                panel.Children.Add(CreateListItem(app));
            }

            ContentHost.Children.Add(panel);
        }

        if (_service.Apps.Count == 0)
        {
            ContentHost.Children.Add(Message("Aucune application trouvée."));
        }
    }

    private void BuildResults(string query)
    {
        var results = _service.Apps
            .Select(a => (App: a, Score: AppNames.MatchScore(a.Name, query)))
            .Where(r => r.Score > 0)
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => r.App)
            .ToList();
        if (results.Count == 0)
        {
            ContentHost.Children.Add(Message($"Aucune application ne correspond à « {query} »."));
            return;
        }

        _firstResult = results[0];
        ContentHost.Children.Add(SectionTitle(results.Count == 1 ? "1 résultat — Entrée pour l'ouvrir" : $"{results.Count} résultats — Entrée ouvre le premier",
            margin: new Thickness(4, 2, 4, 6)));
        var panel = TilesPanel(results, null, null);
        if (panel.Children.OfType<Grid>().FirstOrDefault() is { } first && first.Children[0] is Border highlight)
        {
            // Premier résultat (Entrée) mis en évidence.
            highlight.BorderThickness = new Thickness(1.5);
            highlight.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        }

        ContentHost.Children.Add(panel);
    }

    /// <summary>Grille des lettres (clic sur une lettre de « Toutes les applications ») : saut direct.</summary>
    private void BuildLetterPicker()
    {
        var present = _service.Apps.Select(a => AppNames.IndexLetter(a.Name)).ToHashSet(StringComparer.Ordinal);
        var grid = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0), MaxWidth = 7 * 64 };
        foreach (var letter in new[] { "#" }.Concat(Enumerable.Range('A', 26).Select(c => ((char)c).ToString())))
        {
            var enabled = present.Contains(letter);
            var text = new TextBlock
            {
                Text = letter,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = enabled ? 1 : 0.3,
            };
            text.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplayFont");
            var cell = HoverCell(text, enabled ? null : string.Empty);
            cell.Width = 60;
            cell.Height = 60;
            cell.Margin = new Thickness(2);
            if (enabled)
            {
                cell.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    _letterPicker = false;
                    Rebuild();
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_letterHeaders.TryGetValue(letter, out var header))
                        {
                            var y = header.TranslatePoint(new Point(0, 0), ContentHost).Y;
                            Scroller.ScrollToVerticalOffset(y);
                        }
                    }, DispatcherPriority.Loaded);
                };
            }
            else
            {
                cell.IsHitTestVisible = false;
            }

            grid.Children.Add(cell);
        }

        ContentHost.Children.Add(grid);
    }

    private List<InstalledApp> Resolve(IEnumerable<string> ids) => ids.Select(_service.Find).OfType<InstalledApp>().ToList();

    // ------------------------------------------------------------------ Éléments

    /// <summary>Grille de tuiles ; <paramref name="sectionId"/> : section de l'accueil (null hors accueil, "" = épinglées).</summary>
    private WrapPanel TilesPanel(IReadOnlyList<InstalledApp> apps, string? sectionId, string? emptyText)
    {
        var panel = new WrapPanel { Tag = sectionId, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 4) };
        if (apps.Count == 0 && emptyText is not null)
        {
            var hint = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(4, 2, 4, 6),
                Child = Message(emptyText, new Thickness(0)),
                Tag = "hint",
            };
            hint.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            hint.Width = Math.Max(300, Scroller.ActualWidth > 0 ? Scroller.ActualWidth - 24 : 880);
            panel.Children.Add(hint);
        }

        foreach (var app in apps)
        {
            panel.Children.Add(CreateTile(app, sectionId));
        }

        if (sectionId is not null)
        {
            panel.AllowDrop = true;
            panel.DragOver += OnPanelDragOver;
            panel.DragLeave += (_, _) => HideDropFeedback(panel);
            panel.Drop += OnPanelDrop;
        }

        return panel;
    }

    private Grid CreateTile(InstalledApp app, string? sectionId)
    {
        var image = new Image { Width = TileIcon, Height = TileIcon, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        LoadIcon(image, app, TileIcon);
        var label = new TextBlock
        {
            Text = app.Name,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 34,
            Margin = new Thickness(6, 8, 6, 0),
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0) };
        stack.Children.Add(image);
        stack.Children.Add(label);

        var tile = HoverCell(stack, app.Name);
        tile.Width = TileWidth;
        tile.Height = TileHeight;
        tile.Tag = app;
        WireAppElement(tile, app, sectionId);
        return tile;
    }

    private Grid CreateListItem(InstalledApp app)
    {
        var image = new Image { Width = ListIcon, Height = ListIcon, Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        LoadIcon(image, app, ListIcon);
        var label = new TextBlock
        {
            Text = app.Name,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var row = new DockPanel();
        DockPanel.SetDock(image, System.Windows.Controls.Dock.Left);
        row.Children.Add(image);
        row.Children.Add(label);

        var cell = HoverCell(row, app.Name);
        cell.Width = ListCellWidth;
        cell.Height = 46;
        cell.Tag = app;
        WireAppElement(cell, app, null);
        return cell;
    }

    /// <summary>Cellule avec fond au survol (bordure de mise en évidence disponible : premier enfant).</summary>
    private static Grid HoverCell(UIElement content, string? tooltip)
    {
        var hover = new Border { CornerRadius = new CornerRadius(10), Opacity = 0, BorderThickness = new Thickness(0) };
        hover.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        var highlight = new Border { CornerRadius = new CornerRadius(10), IsHitTestVisible = false };
        var cell = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(2) };
        cell.Children.Add(highlight);
        cell.Children.Add(hover);
        cell.Children.Add(content);
        if (!string.IsNullOrEmpty(tooltip))
        {
            cell.ToolTip = tooltip;
            ToolTipService.SetInitialShowDelay(cell, 700);
        }

        cell.MouseEnter += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(100)));
        cell.MouseLeave += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)));
        return cell;
    }

    private async void LoadIcon(Image image, InstalledApp app, double sizeDip)
    {
        var pixels = Math.Max(32, (int)Math.Ceiling(sizeDip * _scale / 16) * 16);
        try
        {
            image.Source = await _service.GetIconAsync(app, pixels);
        }
        catch (Exception ex)
        {
            Log.Debug($"[lanceur] icône de {app.Name} : {ex.Message}");
        }
    }

    private FrameworkElement SectionTitle(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = margin };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    private FrameworkElement LetterHeader(string letter)
    {
        var t = new TextBlock
        {
            Text = letter,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(10, 2, 10, 2),
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        t.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplayFont");
        var cell = HoverCell(t, "Aller à une lettre");
        cell.HorizontalAlignment = HorizontalAlignment.Left;
        cell.Margin = new Thickness(2, 10, 0, 2);
        cell.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _letterPicker = true;
            Rebuild();
            Scroller.ScrollToTop();
        };
        return cell;
    }

    private static TextBlock Message(string text, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(4, 12, 4, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    // ------------------------------------------------------------------ Groupes

    private FrameworkElement GroupHeader(LauncherGroup group)
    {
        var header = new DockPanel { Margin = new Thickness(4, 18, 4, 6), Background = Brushes.Transparent, LastChildFill = true };
        var confirming = _confirmDeleteGroup == group.Id;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Opacity = confirming ? 1 : 0 };
        DockPanel.SetDock(actions, System.Windows.Controls.Dock.Right);
        actions.Children.Add(SmallButton("\uE8AC", null, "Renommer le groupe", () => StartRename(group.Id)));
        actions.Children.Add(confirming
            ? SmallButton("\uE74D", "Supprimer le groupe ?", "Cliquez de nouveau pour supprimer (les applications restent installées)", () => ConfirmDelete(group.Id), danger: true)
            : SmallButton("\uE74D", null, "Supprimer le groupe", () => ConfirmDelete(group.Id)));
        header.Children.Add(actions);
        header.MouseEnter += (_, _) => actions.Opacity = 1;
        header.MouseLeave += (_, _) => actions.Opacity = _confirmDeleteGroup == group.Id ? 1 : 0;

        if (_renamingGroup == group.Id)
        {
            var box = new TextBox
            {
                Text = group.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                MaxLength = LauncherLayout.MaxNameLength,
                MinWidth = 260,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var committed = false;
            void Commit()
            {
                if (committed || _renamingGroup != group.Id)
                {
                    return;
                }

                committed = true;
                _renamingGroup = null;
                var name = box.Text;
                _service.Update(l => l.RenameGroup(group.Id, name));
                Rebuild(keepScroll: true);
            }

            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    Commit();
                }
            };
            box.LostKeyboardFocus += (_, _) => Commit();
            header.Children.Add(box);
            Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
                box.SelectAll();
            }, DispatcherPriority.Input);
        }
        else
        {
            var title = new TextBlock { Text = group.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Double-clic pour renommer" };
            title.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplayFont");
            title.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    e.Handled = true;
                    StartRename(group.Id);
                }
            };
            var count = new TextBlock { Text = $"  ·  {group.Apps.Count}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(title);
            line.Children.Add(count);
            header.Children.Add(line);
        }

        return header;
    }

    private static Button SmallButton(string glyph, string? text, string tooltip, Action click, bool danger = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        content.Children.Add(icon);
        if (text is not null)
        {
            content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }

        var button = new Button { Content = content, ToolTip = tooltip, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(4, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "GhostButton");
        if (danger)
        {
            button.SetResourceReference(ForegroundProperty, "DangerBrush");
        }

        button.Click += (_, _) => click();
        return button;
    }

    private void StartRename(string groupId)
    {
        _renamingGroup = groupId;
        _confirmDeleteGroup = null;
        Rebuild(keepScroll: true);
    }

    private void ConfirmDelete(string groupId)
    {
        if (_confirmDeleteGroup == groupId)
        {
            _confirmDeleteGroup = null;
            _confirmTimer.Stop();
            _service.Update(l => l.RemoveGroup(groupId));
            return;
        }

        _confirmDeleteGroup = groupId;
        _confirmTimer.Stop();
        _confirmTimer.Start();
        Rebuild(keepScroll: true);
    }

    /// <summary>Crée un groupe (avec une application, déplacée depuis <paramref name="fromSection"/> s'il y a lieu) et le renomme.</summary>
    private void CreateGroup(string? appId, string? fromSection)
    {
        string? id = null;
        _service.Update(l =>
        {
            if (appId is not null && fromSection is not null)
            {
                if (fromSection.Length == 0)
                {
                    l.Unpin(appId);
                }
                else
                {
                    l.RemoveFromGroup(fromSection, appId);
                }
            }

            id = l.AddGroup(null, appId is null ? null : new[] { appId }).Id;
        });

        if (HomeTab.IsChecked != true || SearchText.Text.Length > 0)
        {
            SearchText.Text = string.Empty;
            HomeTab.IsChecked = true;
        }

        _renamingGroup = id;
        Rebuild();
        Dispatcher.BeginInvoke(() => Scroller.ScrollToEnd(), DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ Clics, menus

    private void WireAppElement(Grid element, InstalledApp app, string? sectionId)
    {
        element.MouseLeftButtonDown += (_, e) =>
        {
            _pressedTile = element;
            _pressPoint = e.GetPosition(this);
            e.Handled = true;
        };
        element.MouseMove += (_, e) =>
        {
            if (sectionId is null || !ReferenceEquals(_pressedTile, element) || e.LeftButton != MouseButtonState.Pressed ||
                (e.GetPosition(this) - _pressPoint).Length < 6)
            {
                return;
            }

            _pressedTile = null;
            StartDrag(element, app, sectionId);
        };
        element.MouseLeftButtonUp += (_, e) =>
        {
            if (ReferenceEquals(_pressedTile, element))
            {
                _pressedTile = null;
                e.Handled = true;
                _service.Launch(app);
            }
        };
        element.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowAppMenu(element, app, sectionId);
        };
    }

    private void ShowAppMenu(FrameworkElement target, InstalledApp app, string? sectionId)
    {
        var layout = _service.Layout;
        var menu = new ContextMenu { PlacementTarget = target };
        DockWindow.AddItem(menu, "Ouvrir", "\uE8A7", () => _service.Launch(app));
        if (!app.IsPackaged)
        {
            DockWindow.AddItem(menu, "Exécuter en tant qu'administrateur", "\uE7EF", () => _service.Launch(app, asAdmin: true));
        }

        if (app.TargetPath is not null)
        {
            DockWindow.AddItem(menu, "Ouvrir l'emplacement du fichier", "\uE838", () => _service.OpenLocation(app));
        }

        menu.Items.Add(new Separator());
        if (layout.IsPinned(app.Id))
        {
            DockWindow.AddItem(menu, "Retirer des épinglées", "\uE77A", () => _service.Update(l => l.Unpin(app.Id)));
        }
        else
        {
            DockWindow.AddItem(menu, "Épingler à l'accueil", "\uE718", () => _service.Update(l => l.Pin(app.Id)));
        }

        var groups = new MenuItem { Header = "Ajouter à un groupe", Icon = new TextBlock { Text = "\uE710" } };
        foreach (var g in layout.Groups.Where(g => !g.Apps.Contains(app.Id, StringComparer.OrdinalIgnoreCase)))
        {
            var groupId = g.Id;
            DockWindow.AddItem(groups, g.Name, "\uE8B7", () => _service.Update(l => l.AddToGroup(groupId, app.Id)));
        }

        if (groups.Items.Count > 0)
        {
            groups.Items.Add(new Separator());
        }

        DockWindow.AddItem(groups, "Nouveau groupe…", "\uE710", () => CreateGroup(app.Id, null));
        menu.Items.Add(groups);
        if (sectionId is { Length: > 0 } current && layout.FindGroup(current) is { } group)
        {
            DockWindow.AddItem(menu, $"Retirer de « {group.Name} »", "\uE711", () => _service.Update(l => l.RemoveFromGroup(current, app.Id)));
        }

        if (_service.DockAvailable)
        {
            menu.Items.Add(new Separator());
            var inDock = _service.IsPinnedToDock(app);
            DockWindow.AddItem(menu, inDock ? "Désépingler du dock" : "Épingler au dock", inDock ? "\uE77A" : "\uE718", () => _service.TogglePinToDock(app));
        }

        menu.IsOpen = true;
    }

    private void ShowPowerMenu()
    {
        var menu = new ContextMenu { PlacementTarget = PowerButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        DockWindow.AddItem(menu, "Verrouiller", "\uE72E", () => _service.Power(PowerAction.Lock));
        DockWindow.AddItem(menu, "Se déconnecter", "\uF3B1", () => _service.Power(PowerAction.SignOut));
        menu.Items.Add(new Separator());
        DockWindow.AddItem(menu, "Mettre en veille", "\uE708", () => _service.Power(PowerAction.Sleep));
        DockWindow.AddItem(menu, "Redémarrer", "\uE777", () => _service.Power(PowerAction.Restart));
        DockWindow.AddItem(menu, "Arrêter", "\uE7E8", () => _service.Power(PowerAction.Shutdown));
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ Glisser-déposer (accueil)

    private sealed record DragPayload(string AppId, string? GroupId);

    private void StartDrag(FrameworkElement tile, InstalledApp app, string sectionId)
    {
        _dragging = true;
        tile.Opacity = 0.35;
        try
        {
            _dragPayload = new DragPayload(app.Id, sectionId.Length == 0 ? null : sectionId);
            DragDrop.DoDragDrop(tile, new DataObject(DragFormat, DragFormat), DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            Log.Debug("[lanceur] glisser-déposer : " + ex.Message);
        }
        finally
        {
            _dragging = false;
            _dragPayload = null;
            tile.Opacity = 1;
            Rebuild(keepScroll: true);
        }
    }

    private void OnPanelDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var panel = (WrapPanel)sender;
        if (!e.Data.GetDataPresent(DragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
        ShowDropFeedback(panel, DropIndex(panel, e.GetPosition(panel)));
    }

    private void OnPanelDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var panel = (WrapPanel)sender;
        HideDropFeedback(panel);
        if (!e.Data.GetDataPresent(DragFormat) || _dragPayload is not { } payload || panel.Tag is not string section)
        {
            return;
        }

        var index = DropIndex(panel, e.GetPosition(panel));
        _service.Update(l => l.MoveApp(payload.AppId, payload.GroupId, section.Length == 0 ? null : section, index));
    }

    /// <summary>Position d'insertion (parmi les tuiles affichées) sous le pointeur.</summary>
    private static int DropIndex(WrapPanel panel, Point p)
    {
        var tiles = panel.Children.OfType<FrameworkElement>().Where(c => c.Tag is InstalledApp).ToList();
        for (var i = 0; i < tiles.Count; i++)
        {
            var origin = tiles[i].TranslatePoint(new Point(0, 0), panel);
            var rect = new Rect(origin, tiles[i].RenderSize);
            if (p.Y < rect.Top || (p.Y <= rect.Bottom && p.X < rect.Left + rect.Width / 2))
            {
                return i;
            }
        }

        return tiles.Count;
    }

    private void ShowDropFeedback(WrapPanel panel, int index)
    {
        var tiles = panel.Children.OfType<FrameworkElement>().Where(c => c.Tag is InstalledApp).ToList();
        if (tiles.Count == 0)
        {
            // Section vide : sa zone d'aide s'allume.
            if (panel.Children.OfType<Border>().FirstOrDefault(b => Equals(b.Tag, "hint")) is { } hint)
            {
                hint.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            }

            return;
        }

        if (_dropMarker is null)
        {
            _dropMarker = new Border
            {
                Width = 4,
                Height = TileHeight - 28,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(-2, 14, -2, 14), // largeur nette nulle : les tuiles ne bougent pas
                IsHitTestVisible = false,
            };
            _dropMarker.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        }

        if (_dropMarker.Parent is Panel previous)
        {
            previous.Children.Remove(_dropMarker);
        }

        var position = index < tiles.Count ? panel.Children.IndexOf(tiles[index]) : panel.Children.Count;
        panel.Children.Insert(position, _dropMarker);
    }

    private void HideDropFeedback(WrapPanel panel)
    {
        if (_dropMarker?.Parent is Panel parent)
        {
            parent.Children.Remove(_dropMarker);
        }

        if (panel.Children.OfType<Border>().FirstOrDefault(b => Equals(b.Tag, "hint")) is { } hint)
        {
            hint.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        }
    }
}
