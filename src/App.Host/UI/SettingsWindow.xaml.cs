using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Haayaa.Core;
using Haayaa.Core.Calendars;
using Haayaa.Core.Input;
using Haayaa.Core.Permissions;
using Haayaa.Core.Settings;
using Haayaa.Core.Theme;
using Haayaa.Core.Widgets;
using Haayaa.Host.Services;
using Haayaa.Native.Input;
// WPF (.NET 9+) définit aussi Window.ThemeMode, qui masque le type du réglage dans une fenêtre : alias explicite.
using AppThemeMode = Haayaa.Core.Settings.ThemeMode;

namespace Haayaa.Host.UI;

/// <summary>Widget installé, tel qu'affiché dans Réglages › Widgets.</summary>
public sealed class InstalledWidgetItem
{
    public InstalledWidgetItem(CatalogItem item, PermissionService permissions, GalleryWidget? update)
    {
        Item = item;
        Update = update;
        var decisions = permissions.Describe(item.Package.Manifest);
        if (decisions.Count == 0)
        {
            PermissionSummary = "Aucune autorisation demandée : fonctionne entièrement isolé.";
        }
        else
        {
            var granted = decisions.Where(d => d.Granted).Select(d => d.Info.Title).ToList();
            var denied = decisions.Where(d => !d.Granted).Select(d => d.Info.Title).ToList();
            var parts = new List<string>();
            if (granted.Count > 0)
            {
                parts.Add("Autorisé : " + string.Join(", ", granted));
            }

            if (denied.Count > 0)
            {
                parts.Add("Refusé : " + string.Join(", ", denied));
            }

            PermissionSummary = string.Join(" · ", parts);
        }

        PermissionsButtonVisibility = decisions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UninstallVisibility = item.Package.IsBuiltIn ? Visibility.Collapsed : Visibility.Visible;
    }

    public CatalogItem Item { get; }

    /// <summary>Version plus récente dans la galerie (null : aucune).</summary>
    public GalleryWidget? Update { get; }

    public string? UpdateText => Update is null ? null : $"Mettre à jour (v{Update.Manifest.Version})";

    public Visibility UpdateVisibility => Update is null ? Visibility.Collapsed : Visibility.Visible;

    public WidgetPackage Package => Item.Package;

    public string Name => Item.Name;

    public string Meta => Item.Meta + (Item.InstancesText.Length > 0 ? " · " + Item.InstancesText.ToLowerInvariant() : string.Empty);

    public string Description => Item.Description;

    public ImageSource? Icon => Item.Icon;

    public string Glyph => Item.Glyph;

    public Brush TileBrush => Item.TileBrush;

    public string PermissionSummary { get; }

    public Visibility PermissionsButtonVisibility { get; }

    public Visibility UninstallVisibility { get; }
}

/// <summary>Agenda, tel qu'affiché dans Réglages › Agendas.</summary>
public sealed class CalendarItem
{
    public CalendarItem(CalendarStatus status)
    {
        var source = status.Source;
        Id = source.Id;
        Name = source.Name;
        Visible = source.Visible;
        ColorBrush = ParseBrush(source.Color);
        var parts = new List<string>
        {
            source.Url is null ? "Fichier importé" : "Abonnement · " + CalendarAddress.Host(source.Url),
            status.EventCount == 1 ? "1 événement" : $"{status.EventCount} événements",
        };
        if (status.Refreshing)
        {
            parts.Add("actualisation…");
        }
        else if (status.UpdatedAt is { } updated && source.Url is not null)
        {
            parts.Add(updated.Date == DateTime.Today ? $"actualisé à {updated:HH:mm}" : $"actualisé le {updated:dd/MM} à {updated:HH:mm}");
        }

        Meta = string.Join(" · ", parts);
        Error = status.Error;
        CanRefresh = !status.Refreshing;
        RefreshVisibility = source.Url is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public string Id { get; }

    public string Name { get; }

    public string Meta { get; }

    public string? Error { get; }

    public Visibility ErrorVisibility => Error is null ? Visibility.Collapsed : Visibility.Visible;

    public bool Visible { get; }

    public bool CanRefresh { get; }

    public Visibility RefreshVisibility { get; }

    public Brush ColorBrush { get; }

    private static Brush ParseBrush(string color)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return Brushes.SteelBlue;
        }
    }
}

/// <summary>Fenêtre des réglages (enregistrés automatiquement dans settings.json).</summary>
public partial class SettingsWindow : Window
{
    private static readonly string[] s_accents =
        { "#7C8CFF", "#4F8CFF", "#2FB3A6", "#3DBA6B", "#E5A23A", "#F0714B", "#E5487C", "#B467E8" };

    private readonly AppHost _app;
    private readonly SettingsStore _settings;
    private bool _loading;

    public SettingsWindow(AppHost app, string? page = null)
    {
        _app = app;
        _settings = app.Settings;
        InitializeComponent();
        WindowTheme.Apply(this);
        Title = $"Réglages — {AppInfo.DisplayName}";
        AppNameText.Text = AppInfo.DisplayName;

        BuildAccentSwatches();
        LoadValues();
        LoadWidgets();
        LoadCalendars();
        LoadAbout();

        _settings.Changed += OnSettingsChanged;
        _app.Catalog.Changed += OnCatalogChanged;
        _app.Permissions.Changed += OnPermissionsChanged;
        _app.Widgets.InstancesChanged += OnCatalogChanged;
        _app.Theme.Changed += OnThemeChanged;
        _app.Updates.Changed += RefreshUpdates;
        _app.Calendars.Changed += LoadCalendars;
        _app.Gallery.Changed += LoadWidgets;
        Closed += (_, _) =>
        {
            _app.Gallery.Changed -= LoadWidgets;
            _settings.Changed -= OnSettingsChanged;
            _app.Calendars.Changed -= LoadCalendars;
            _app.Updates.Changed -= RefreshUpdates;
            _app.Catalog.Changed -= OnCatalogChanged;
            _app.Permissions.Changed -= OnPermissionsChanged;
            _app.Widgets.InstancesChanged -= OnCatalogChanged;
            _app.Theme.Changed -= OnThemeChanged;
            _app.SuspendEditHotKey(false);
        };

        ShowPage(page ?? "General");
    }

    /// <summary>Affiche une page (« General », « Appearance », « Widgets », « Edit », « Dock », « Calendars », « About »).</summary>
    public void ShowPage(string page)
    {
        foreach (ListBoxItem item in Nav.Items)
        {
            if ((string)item.Tag == page)
            {
                Nav.SelectedItem = item;
                return;
            }
        }

        Nav.SelectedIndex = 0;
    }

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        var tag = (Nav.SelectedItem as ListBoxItem)?.Tag as string ?? "General";
        GeneralPage.Visibility = tag == "General" ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = tag == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        WidgetsPage.Visibility = tag == "Widgets" ? Visibility.Visible : Visibility.Collapsed;
        EditPage.Visibility = tag == "Edit" ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = tag == "Dock" ? Visibility.Visible : Visibility.Collapsed;
        CalendarsPage.Visibility = tag == "Calendars" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.ScrollToTop();
        if (tag == "Widgets" && _app.Catalog.Packages.Any(p => p.IsFromGallery))
        {
            _ = _app.Gallery.LoadAsync(); // pour signaler leurs mises à jour
        }
    }

    // ------------------------------------------------------------------ Chargement

    private void LoadValues()
    {
        _loading = true;
        try
        {
            var s = _settings.Current;
            StartupToggle.IsChecked = StartupRegistration.IsEnabled();
            LayerBehind.IsChecked = s.General.Layer == WidgetLayer.BehindIcons;
            LayerAbove.IsChecked = s.General.Layer == WidgetLayer.AboveIcons;
            DevToggle.IsChecked = s.General.DeveloperMode;
            MemorySaverToggle.IsChecked = s.General.WidgetMemorySaver;
            AutoUpdateToggle.IsChecked = s.General.CheckForUpdates;
            DataRow.Description = _app.Paths.RoamingDir;

            ThemeSystem.IsChecked = s.Appearance.Theme == AppThemeMode.System;
            ThemeDark.IsChecked = s.Appearance.Theme == AppThemeMode.Dark;
            ThemeLight.IsChecked = s.Appearance.Theme == AppThemeMode.Light;
            foreach (RadioButton swatch in AccentPanel.Children)
            {
                swatch.IsChecked = string.Equals(swatch.Tag as string ?? string.Empty, s.Appearance.AccentColor ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            WallpaperColorsToggle.IsChecked = s.Appearance.UseWallpaperColors;
            BlurToggle.IsChecked = s.Appearance.Blur;
            ShadowToggle.IsChecked = s.Appearance.Shadow;
            OpacitySlider.Value = s.Appearance.CardOpacity;
            OpacityText.Text = $"{s.Appearance.CardOpacity:P0}";
            RadiusSlider.Value = s.Appearance.CornerRadius;
            RadiusText.Text = $"{s.Appearance.CornerRadius:0} px";
            PalettePreview.ItemsSource = _app.Wallpaper.PrimaryPalette
                .Take(6).Select(c => new SolidColorBrush(UiTheme.ToColor(c.Color))).ToList();

            HotKeyBox.Text = CurrentHotKey().ToDisplayString();
            SnapToggle.IsChecked = s.Edit.SnapToGrid;
            GridSlider.Value = s.Edit.GridSize;
            GridText.Text = $"{s.Edit.GridSize} px";
            ShowGridToggle.IsChecked = s.Edit.ShowGrid;

            DockToggle.IsChecked = s.Dock.Enabled;
            DockBottom.IsChecked = s.Dock.Position == DockPosition.Bottom;
            DockLeft.IsChecked = s.Dock.Position == DockPosition.Left;
            DockRight.IsChecked = s.Dock.Position == DockPosition.Right;
            DockAutoHide.IsChecked = s.Dock.AutoHide;
            DockHideMaximized.IsChecked = s.Dock.HideOnMaximized;
            DockHideMaximized.IsEnabled = !s.Dock.AutoHide;
            DockReplace.IsChecked = s.Dock.ReplaceTaskbar;
            DockIconSlider.Value = s.Dock.IconSize;
            DockIconText.Text = $"{s.Dock.IconSize} px";
            DockMagnify.IsChecked = s.Dock.Magnify;
            DockClock.IsChecked = s.Dock.ShowClock;
            DockRunning.IsChecked = s.Dock.ShowRunningApps;
            DockLauncher.IsChecked = s.Dock.UseLauncher;
            DockWinKey.IsChecked = s.Dock.WinKeyOpensLauncher;
            DockWinKey.IsEnabled = s.Dock.UseLauncher;
            DockSystemIcons.IsChecked = s.Dock.ShowSystemIcons;
            DockTrayIcons.IsChecked = s.Dock.ShowTrayIcons;
        }
        finally
        {
            _loading = false;
        }
    }

    private HotKeyGesture CurrentHotKey()
    {
        var e = _settings.Current.Edit;
        return HotKeyGesture.TryParse(e.HotKey, out var g) ? g : HotKeyGesture.TryParse(EditSettings.DefaultHotKey, out var d) ? d : default;
    }

    private void BuildAccentSwatches()
    {
        var auto = new RadioButton
        {
            Style = (Style)FindResource("Swatch"),
            GroupName = "Accent",
            Tag = string.Empty,
            ToolTip = "Automatique (Windows ou fond d'écran)",
            Background = new LinearGradientBrush(Color.FromRgb(0x7C, 0x8C, 0xFF), Color.FromRgb(0x2F, 0xB3, 0xA6), 45),
            Content = new TextBlock { Text = "A", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 11 },
        };
        auto.Click += OnAccentClicked;
        AccentPanel.Children.Add(auto);
        foreach (var hex in s_accents)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                GroupName = "Accent",
                Tag = hex,
                ToolTip = hex,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
            };
            swatch.Click += OnAccentClicked;
            AccentPanel.Children.Add(swatch);
        }
    }

    private void LoadWidgets()
    {
        var items = _app.Catalog.Packages
            .Where(p => !p.Id.StartsWith("haayaa.diagnostics.", StringComparison.Ordinal))
            .Select(p => new InstalledWidgetItem(new CatalogItem(p, _app.Widgets.CountInstances(p.Id)), _app.Permissions, _app.Gallery.UpdateFor(p)))
            .OrderBy(i => i.Package.IsBuiltIn ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        WidgetList.ItemsSource = items;
        WidgetList.Visibility = AvailableTab.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;

        var available = _app.Gallery.Available.Select(w => new GalleryItem(w, _app.Gallery.InstallingId)).ToList();
        AvailablePanel.Visibility = AvailableTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GalleryList.ItemsSource = available;
        GalleryMessage.Text = _app.Gallery.Message;
        GalleryMessage.Visibility = available.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GalleryRetry.Visibility = available.Count == 0 && _app.Gallery.Error is not null ? Visibility.Visible : Visibility.Collapsed;

        var offscreen = _app.Widgets.GetOffscreenPlacements();
        OffscreenBanner.Visibility = offscreen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (offscreen.Count > 0)
        {
            var screens = string.Join(", ", offscreen.Select(o => o.MonitorName).Distinct());
            OffscreenText.Text = $"{offscreen.Count} widget{(offscreen.Count > 1 ? "s sont" : " est")} sur un écran actuellement déconnecté ({screens}). " +
                                 "Ils réapparaîtront quand l'écran sera rebranché.";
        }

        var errors = _app.Catalog.LoadErrors;
        LoadErrorsPanel.Visibility = errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadErrorsList.ItemsSource = errors.ToList();
    }

    private void LoadAbout()
    {
        AboutName.Text = AppInfo.DisplayName;
        AboutVersion.Text = $"Version {AppInfo.Version}";
        RepositoryRow.Description = AppInfo.RepositoryUrl.Replace("https://", string.Empty, StringComparison.Ordinal);
        RefreshUpdates();
        var desktop = _app.Desktop?.Attachment.Windows;
        var lines = new List<string>
        {
            $"Windows        {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})",
            $".NET           {Environment.Version}",
            $"WebView2       {Widgets.WebViewEnvironmentProvider.GetRuntimeVersion() ?? "non installé"}",
            $"Bureau         {desktop?.Structure.ToString() ?? "non accroché"}",
            $"Écrans         {string.Join(" · ", _app.Desktop?.Monitors.Select(m => $"{m.FriendlyName} {m.Bounds.Width}×{m.Bounds.Height} @{m.Scale:P0}") ?? Array.Empty<string>())}",
            $"Réglages       {_app.Paths.SettingsFile}",
            $"Disposition    {_app.Paths.LayoutFile}",
            $"Widgets tiers  {_app.Paths.UserWidgetsDir}",
            $"Journaux       {_app.Paths.LogsDir}",
        };
        AboutDetails.Text = string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ Événements externes

    private void OnSettingsChanged(AppSettings s) => Dispatcher.BeginInvoke(LoadValues);

    private void OnCatalogChanged() => Dispatcher.BeginInvoke(LoadWidgets);

    private void OnPermissionsChanged(string widgetId) => Dispatcher.BeginInvoke(LoadWidgets);

    private void OnThemeChanged() => Dispatcher.BeginInvoke(() =>
    {
        PalettePreview.ItemsSource = _app.Wallpaper.PrimaryPalette
            .Take(6).Select(c => new SolidColorBrush(UiTheme.ToColor(c.Color))).ToList();
    });

    // ------------------------------------------------------------------ Général

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        var wanted = StartupToggle.IsChecked == true;
        if (!StartupRegistration.SetEnabled(wanted))
        {
            StartupToggle.IsChecked = !wanted;
        }

        _settings.Update(s => s.General.StartWithWindows = StartupToggle.IsChecked == true);
    }

    private void OnLayerChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var layer = LayerAbove.IsChecked == true ? WidgetLayer.AboveIcons : WidgetLayer.BehindIcons;
        _settings.Update(s => s.General.Layer = layer);
    }

    private void OnDevChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.General.DeveloperMode = DevToggle.IsChecked == true);

    private void OnMemorySaverChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.General.WidgetMemorySaver = MemorySaverToggle.IsChecked == true);

    // ------------------------------------------------------------------ Mises à jour

    private void RefreshUpdates()
    {
        var updates = _app.Updates;
        UpdateRow.Description = updates.Status;
        UpdateCheckButton.IsEnabled = updates.IsSupported && !updates.IsChecking;
        UpdateInstallButton.Visibility = updates.ReadyVersion is null ? Visibility.Collapsed : Visibility.Visible;
        AutoUpdateToggle.IsEnabled = updates.IsSupported;
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e) => await _app.Updates.CheckAsync();

    private void OnInstallUpdate(object sender, RoutedEventArgs e) => _app.Updates.RestartAndInstall();

    private void OnAutoUpdateChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.General.CheckForUpdates = AutoUpdateToggle.IsChecked == true);

    private void OnShowWelcome(object sender, RoutedEventArgs e) => _app.ShowWelcome();

    private void OnOpenRepository(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Aucun navigateur : rien à faire.
        }
    }

    private void OnOpenData(object sender, RoutedEventArgs e) => OpenFolder(_app.Paths.RoamingDir);

    private void OnOpenLogs(object sender, RoutedEventArgs e) => OpenFolder(_app.Paths.LogsDir);

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Rien à faire : l'Explorateur n'a pas pu s'ouvrir.
        }
    }

    // ------------------------------------------------------------------ Apparence

    private void OnThemeChanged(object sender, RoutedEventArgs e)
    {
        var mode = ThemeDark.IsChecked == true ? AppThemeMode.Dark : ThemeLight.IsChecked == true ? AppThemeMode.Light : AppThemeMode.System;
        _settings.Update(s => s.Appearance.Theme = mode);
    }

    private void OnAccentClicked(object sender, RoutedEventArgs e)
    {
        var hex = (sender as RadioButton)?.Tag as string;
        _settings.Update(s => s.Appearance.AccentColor = string.IsNullOrEmpty(hex) ? null : hex);
    }

    private void OnWallpaperColorsChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.Appearance.UseWallpaperColors = WallpaperColorsToggle.IsChecked == true);

    private void OnBlurChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.Appearance.Blur = BlurToggle.IsChecked == true);

    private void OnShadowChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.Appearance.Shadow = ShadowToggle.IsChecked == true);

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText is null)
        {
            return; // InitializeComponent en cours
        }

        OpacityText.Text = $"{e.NewValue:P0}";
        if (!_loading && IsLoaded)
        {
            var v = Math.Round(e.NewValue, 2);
            _settings.Update(s => s.Appearance.CardOpacity = v);
        }
    }

    private void OnRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RadiusText is null)
        {
            return;
        }

        RadiusText.Text = $"{e.NewValue:0} px";
        if (!_loading && IsLoaded)
        {
            var v = Math.Round(e.NewValue);
            _settings.Update(s => s.Appearance.CornerRadius = v);
        }
    }

    // ------------------------------------------------------------------ Widgets

    private void OnInstallWidget(object sender, RoutedEventArgs e)
    {
        if (_app.Actions.InstallInteractive(this) is { } installed)
        {
            _app.Widgets.AddWidget(installed.Id);
        }
    }

    /// <summary>Affiche l'onglet « Disponibles » de la page Widgets.</summary>
    public void ShowAvailableWidgets() => AvailableTab.IsChecked = true;

    private void OnWidgetTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        if (AvailableTab.IsChecked == true)
        {
            _ = _app.Gallery.LoadAsync();
        }

        LoadWidgets();
    }

    private void OnRetryGallery(object sender, RoutedEventArgs e) => _ = _app.Gallery.LoadAsync(again: true);

    private async void OnDownloadWidget(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryItem item && await _app.Gallery.InstallAsync(item.Widget, this) is { } installed &&
            _app.Widgets.CountInstances(installed.Id) == 0)
        {
            _app.Widgets.AddWidget(installed.Id);
        }
    }

    private async void OnUpdateWidget(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is InstalledWidgetItem { Update: { } update })
        {
            await _app.Gallery.InstallAsync(update, this);
        }
    }

    private void OnOpenWidgetsFolder(object sender, RoutedEventArgs e) => _app.Actions.OpenUserWidgetsFolder();

    private void OnAddToDesktop(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is InstalledWidgetItem item && _app.Actions.EnsurePermissions(item.Package, this))
        {
            _app.Widgets.AddWidget(item.Package.Id);
        }
    }

    private void OnEditPermissions(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is InstalledWidgetItem item)
        {
            _app.Actions.EditPermissions(item.Package, this);
        }
    }

    private void OnUninstall(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is InstalledWidgetItem item)
        {
            _app.Actions.Uninstall(item.Package, this);
        }
    }

    private void OnBringBack(object sender, RoutedEventArgs e)
    {
        _app.Widgets.BringBackOffscreenWidgets();
        LoadWidgets();
    }

    // ------------------------------------------------------------------ Agendas

    private void LoadCalendars()
    {
        var items = _app.Calendars.Statuses.Select(s => new CalendarItem(s)).ToList();
        CalendarList.ItemsSource = items;
        CalendarsEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshCalendarsButton.IsEnabled = items.Any(i => i.RefreshVisibility == Visibility.Visible && i.CanRefresh);
    }

    private void ShowCalendarStatus(string text, bool error)
    {
        CalendarStatusText.Text = text;
        CalendarStatusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "TextMutedBrush");
        CalendarStatusText.Visibility = Visibility.Visible;
    }

    private void OnCalendarUrlChanged(object sender, TextChangedEventArgs e) =>
        CalendarUrlHint.Visibility = CalendarUrlBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnCalendarUrlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnSubscribeCalendar(sender, e);
        }
    }

    private async void OnSubscribeCalendar(object sender, RoutedEventArgs e)
    {
        if (!SubscribeButton.IsEnabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(CalendarUrlBox.Text))
        {
            ShowCalendarStatus("Collez d'abord le lien iCal de l'agenda.", error: true);
            CalendarUrlBox.Focus();
            return;
        }

        SubscribeButton.IsEnabled = false;
        CalendarUrlBox.IsEnabled = false;
        ShowCalendarStatus("Téléchargement de l'agenda…", error: false);
        try
        {
            var source = await _app.Calendars.SubscribeAsync(CalendarUrlBox.Text);
            CalendarUrlBox.Clear();
            ShowCalendarStatus($"« {source.Name} » ajouté : ses événements apparaissent dans le widget Calendrier.", error: false);
        }
        catch (Exception ex) when (ex is CalendarException or System.Net.Http.HttpRequestException or TaskCanceledException
                                       or System.IO.IOException or UnauthorizedAccessException)
        {
            ShowCalendarStatus(ex switch
            {
                CalendarException => ex.Message,
                TaskCanceledException => "Le serveur de l'agenda ne répond pas. Réessayez plus tard.",
                System.Net.Http.HttpRequestException => "Connexion impossible : vérifiez le lien et votre connexion à Internet.",
                _ => "Enregistrement impossible : " + ex.Message,
            }, error: true);
        }
        finally
        {
            SubscribeButton.IsEnabled = true;
            CalendarUrlBox.IsEnabled = true;
        }
    }

    private async void OnImportCalendar(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importer un agenda",
            Filter = "Agenda iCalendar (*.ics)|*.ics|Tous les fichiers (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var source = await _app.Calendars.ImportAsync(dialog.FileName);
            ShowCalendarStatus($"« {source.Name} » importé : ses événements apparaissent dans le widget Calendrier. " +
                               "Pour suivre les changements de l'agenda, préférez son lien iCal.", error: false);
        }
        catch (Exception ex) when (ex is CalendarException or System.IO.IOException or UnauthorizedAccessException)
        {
            ShowCalendarStatus(ex is CalendarException ? ex.Message : "Lecture impossible : " + ex.Message, error: true);
        }
    }

    private async void OnRefreshCalendars(object sender, RoutedEventArgs e) => await _app.Calendars.RefreshAsync();

    private async void OnRefreshCalendar(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CalendarItem item)
        {
            await _app.Calendars.RefreshAsync(item.Id);
        }
    }

    private void OnCalendarVisible(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: CalendarItem item } box)
        {
            _app.Calendars.Update(item.Id, s => s.Visible = box.IsChecked == true);
        }
    }

    private void OnCalendarColor(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CalendarItem item)
        {
            _app.Calendars.Update(item.Id, s => s.Color = CalendarService.NextColorAfter(s.Color));
        }
    }

    private void OnRemoveCalendar(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CalendarItem item)
        {
            return;
        }

        var answer = MessageBox.Show(this, $"Retirer l'agenda « {item.Name} » ? Ses événements ne s'afficheront plus dans le widget Calendrier.",
            AppInfo.DisplayName, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK)
        {
            _app.Calendars.Remove(item.Id);
        }
    }

    // ------------------------------------------------------------------ Édition

    private void OnHotKeyFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Le raccourci actuel est suspendu pendant la saisie (sinon il serait intercepté par Windows).
        _app.SuspendEditHotKey(true);
        HotKeyStatus.Text = "Appuyez sur la nouvelle combinaison…";
    }

    private void OnHotKeyBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        _app.SuspendEditHotKey(false);
        HotKeyBox.Text = CurrentHotKey().ToDisplayString();
        if (HotKeyStatus.Text == "Appuyez sur la nouvelle combinaison…")
        {
            HotKeyStatus.Text = string.Empty;
        }
    }

    private void OnHotKeyKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Escape or Key.Tab)
        {
            Keyboard.ClearFocus();
            Nav.Focus();
            return;
        }

        var modifiers = HotKeyModifiers.None;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            modifiers |= HotKeyModifiers.Control;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            modifiers |= HotKeyModifiers.Alt;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            modifiers |= HotKeyModifiers.Shift;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0)
        {
            modifiers |= HotKeyModifiers.Win;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (HotKeyGesture.IsModifierKey(vk) || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            HotKeyBox.Text = new HotKeyGesture(modifiers, 0x41).ToDisplayString()[..^1] + "…";
            return;
        }

        var gesture = new HotKeyGesture(modifiers, vk);
        HotKeyBox.Text = gesture.ToDisplayString();
        if (!gesture.IsValid)
        {
            HotKeyStatus.Text = "Utilisez au moins Ctrl, Alt ou Win avec une touche.";
            return;
        }

        // Ctrl+Alt équivaut à AltGr : refusé si la combinaison sert à taper un caractère (« € » avec AltGr+E).
        var shift = gesture.Modifiers.HasFlag(HotKeyModifiers.Shift);
        if (gesture.UsesAltGr && KeyboardLayouts.AltGrCharacter(gesture.VirtualKey, shift) is { } character)
        {
            var altGr = "AltGr+" + (shift ? "Maj+" : string.Empty) + HotKeyGesture.KeyName(gesture.VirtualKey);
            HotKeyStatus.Text = $"{gesture.ToDisplayString()} revient à {altGr}, qui tape « {character} » : choisissez une autre " +
                                $"combinaison, avec Win par exemple ({DefaultHotKeyText}).";
            return;
        }

        if (!_app.HotKeys.IsAvailable(gesture, AppHost.EditHotKeyId))
        {
            HotKeyStatus.Text = $"{gesture.ToDisplayString()} est déjà utilisé par une autre application.";
            return;
        }

        _settings.Update(s => s.Edit.HotKey = gesture.ToString());
        HotKeyStatus.Text = $"Raccourci enregistré : {gesture.ToDisplayString()}";
        Keyboard.ClearFocus();
        Nav.Focus();
    }

    private static string DefaultHotKeyText =>
        HotKeyGesture.TryParse(EditSettings.DefaultHotKey, out var g) ? g.ToDisplayString() : EditSettings.DefaultHotKey;

    private void OnHotKeyReset(object sender, RoutedEventArgs e)
    {
        _settings.Update(s => s.Edit.HotKey = EditSettings.DefaultHotKey);
        HotKeyBox.Text = DefaultHotKeyText;
        HotKeyStatus.Text = $"Raccourci par défaut : {DefaultHotKeyText}";
    }

    private void OnSnapChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.Edit.SnapToGrid = SnapToggle.IsChecked == true);

    private void OnShowGridChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.Edit.ShowGrid = ShowGridToggle.IsChecked == true);

    private void OnGridChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GridText is null)
        {
            return;
        }

        GridText.Text = $"{e.NewValue:0} px";
        if (!_loading && IsLoaded)
        {
            var v = (int)Math.Round(e.NewValue);
            _settings.Update(s => s.Edit.GridSize = v);
        }
    }

    private void OnEnterEdit(object sender, RoutedEventArgs e)
    {
        _app.EditMode?.Enter();
        WindowState = WindowState.Minimized;
    }

    // ------------------------------------------------------------------ Dock

    private void OnDockChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var position = DockLeft.IsChecked == true ? DockPosition.Left : DockRight.IsChecked == true ? DockPosition.Right : DockPosition.Bottom;
        _settings.Update(s =>
        {
            s.Dock.Enabled = DockToggle.IsChecked == true;
            s.Dock.Position = position;
            s.Dock.AutoHide = DockAutoHide.IsChecked == true;
            s.Dock.HideOnMaximized = DockHideMaximized.IsChecked == true;
            s.Dock.ReplaceTaskbar = DockReplace.IsChecked == true;
            s.Dock.Magnify = DockMagnify.IsChecked == true;
            s.Dock.ShowClock = DockClock.IsChecked == true;
            s.Dock.ShowRunningApps = DockRunning.IsChecked == true;
            s.Dock.UseLauncher = DockLauncher.IsChecked == true;
            s.Dock.WinKeyOpensLauncher = DockWinKey.IsChecked == true;
            s.Dock.ShowSystemIcons = DockSystemIcons.IsChecked == true;
            s.Dock.ShowTrayIcons = DockTrayIcons.IsChecked == true;
        });
    }

    private void OnDockIconChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DockIconText is null)
        {
            return;
        }

        DockIconText.Text = $"{e.NewValue:0} px";
        if (!_loading && IsLoaded)
        {
            var v = (int)Math.Round(e.NewValue);
            _settings.Update(s => s.Dock.IconSize = v);
        }
    }
}
