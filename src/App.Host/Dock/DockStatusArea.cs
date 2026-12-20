using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Host.UI;
using Haayaa.Native.Audio;
using Haayaa.Native.Shell;
using Haayaa.SystemInfo;

namespace Haayaa.Host.Dock;

/// <summary>
/// Zone d'état du dock, à côté de l'horloge : icônes des applications en arrière-plan (zone de notification),
/// réseau, son et batterie. Chaque indicateur ouvre un petit panneau au-dessus du dock (ou à côté d'une barre latérale).
/// </summary>
public sealed class DockStatusArea : IDisposable
{
    /// <summary>Place autour d'un panneau pour son ombre (DIP).</summary>
    private const double ShadowRoom = 18;

    /// <summary>Écart entre le dock et un panneau (DIP).</summary>
    private const double FlyoutGap = 12;

    private const double TrayListWidth = 264;

    private readonly WrapPanel _trayPanel;
    private readonly WrapPanel _statusPanel;
    private readonly Dispatcher _dispatcher;
    private readonly Grid _chevron;
    private readonly TextBlock _chevronGlyph;
    private readonly Grid _networkButton;
    private readonly TextBlock _networkGlyph;
    private readonly Grid _volumeButton;
    private readonly TextBlock _volumeGlyph;
    private readonly Grid _batteryButton;
    private readonly TextBlock _batteryGlyph;
    private readonly List<Grid> _inlineTray = new();
    private readonly DispatcherTimer _trayRefresh;
    private readonly DispatcherTimer _slowTimer;
    private readonly DispatcherTimer _volumeApply;
    private readonly DispatcherTimer _flyoutClose;
    private readonly Dictionary<string, (PixelImage? Source, bool Dark, ImageSource? Image)> _trayImages = new();
    private List<NotifyIconPreference> _prefs = new();
    private NotificationAreaHost? _host;
    private NetworkStatusMonitor? _network;
    private System.Threading.Timer? _audioTimer;
    private int _audioPolling;
    private AudioState _audio = new(false, null, null, 0, false);
    private BatteryInfo? _battery;
    private bool _showSystem;
    private DockPosition _edge = DockPosition.Bottom;
    private double _icon = 44;
    private double _cellW = 64;
    private double _cellH = 58;
    private string _inlineKey = string.Empty;
    private Popup? _popup;
    private string? _popupOwner;
    private string? _lastClosedOwner;
    private DateTime _popupClosedAt = DateTime.MinValue;
    private StackPanel? _trayFlyoutIcons;
    private (string Key, TrayMouseAction Action)? _afterFlyoutClosed;
    private bool _ownMenuOpen;
    private Slider? _volumeSlider;
    private TextBlock? _volumeValue;
    private TextBlock? _muteGlyph;
    private float? _pendingVolume;
    private bool _syncingSlider;
    private bool _disposed;

    public DockStatusArea(WrapPanel trayPanel, WrapPanel statusPanel)
    {
        _trayPanel = trayPanel;
        _statusPanel = statusPanel;
        _dispatcher = trayPanel.Dispatcher;

        _chevronGlyph = Glyph("\uE70E", 14);
        _chevron = MakeButton(_chevronGlyph, "Afficher les icônes cachées");
        WireFlyoutButton(_chevron, "tray", BuildTrayFlyout, TrayListWidth + 34);

        _networkGlyph = Glyph("\uE774", 16);
        _networkButton = MakeButton(_networkGlyph, "Réseau");
        WireFlyoutButton(_networkButton, "network", BuildNetworkFlyout, 300);

        _volumeGlyph = Glyph("\uE995", 16);
        _volumeButton = MakeButton(_volumeGlyph, "Son");
        WireFlyoutButton(_volumeButton, "sound", BuildSoundFlyout, 320);
        _volumeButton.MouseWheel += OnVolumeWheel;

        _batteryGlyph = Glyph("\uE83F", 16);
        _batteryButton = MakeButton(_batteryGlyph, "Batterie");
        WireFlyoutButton(_batteryButton, "battery", BuildBatteryFlyout, 290);

        UiTheme.Changed += OnThemeChanged;
        _trayPanel.Children.Add(_chevron);
        _statusPanel.Children.Add(_networkButton);
        _statusPanel.Children.Add(_volumeButton);
        _statusPanel.Children.Add(_batteryButton);

        _trayRefresh = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _trayRefresh.Tick += (_, _) => RefreshTray();

        // Batterie et choix des icônes affichées (Paramètres de Windows) : relus de temps en temps.
        _slowTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _slowTimer.Tick += (_, _) =>
        {
            if (_showSystem)
            {
                ApplyBattery(SystemMonitor.ReadBattery());
            }

            if (_host is not null)
            {
                RefreshTray(rereadPreferences: true);
            }
        };

        // Volume réglé au curseur : appliqué au plus toutes les 40 ms.
        _volumeApply = new DispatcherTimer(DispatcherPriority.Input, _dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        _volumeApply.Tick += (_, _) => ApplyPendingVolume();

        _flyoutClose = new DispatcherTimer(DispatcherPriority.Input, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(GetDoubleClickTime(), 200, 900) + 60),
        };
        _flyoutClose.Tick += (_, _) =>
        {
            _flyoutClose.Stop();
            ClosePopup();
        };

        UpdateVisibility();
    }

    /// <summary>La taille de la zone a changé (icônes ajoutées ou retirées) : le dock doit se redimensionner.</summary>
    public event Action? SizeChanged;

    /// <summary>Vrai pendant qu'un panneau est ouvert (le dock ne doit pas se masquer).</summary>
    /// <summary>
    /// Menu de l'icône de Haayaa : ouvert ici, rattaché au dock comme le menu du dock lui-même. Relayé par la zone de
    /// notification, il s'ouvrait sans propriétaire hors du clic et se refermait aussitôt.
    /// </summary>
    public Func<ContextMenu?>? OwnMenuFactory { get; set; }

    public bool IsBusy => _popup is { IsOpen: true } || _ownMenuOpen;

    /// <summary>Choisit les indicateurs affichés : réseau/son/batterie, et la zone de notification (null : aucune).</summary>
    public void SetSources(bool showSystem, NotificationAreaHost? host)
    {
        if (!ReferenceEquals(host, _host))
        {
            if (_host is not null)
            {
                _host.IconChanged -= OnHostIconChanged;
                _host.IconRemoved -= OnHostIconRemoved;
            }

            _host = host;
            _trayImages.Clear();
            _inlineKey = "?";
            if (host is not null)
            {
                host.IconChanged += OnHostIconChanged;
                host.IconRemoved += OnHostIconRemoved;
            }

            RefreshTray(rereadPreferences: true);
        }

        if (showSystem != _showSystem)
        {
            _showSystem = showSystem;
            if (showSystem)
            {
                StartSystemSources();
            }
            else
            {
                StopSystemSources();
            }
        }

        if (showSystem || host is not null)
        {
            _slowTimer.Start();
        }
        else
        {
            _slowTimer.Stop();
        }

        UpdateVisibility();
    }

    /// <summary>Adapte la zone au bord du dock et à la taille des icônes.</summary>
    public void ApplyLayout(DockPosition edge, double icon, double cellW, double cellH, Thickness hoverMargin)
    {
        var horizontal = edge == DockPosition.Bottom;
        _edge = edge;
        _icon = icon;
        _cellW = cellW;
        _cellH = cellH;

        foreach (var panel in new[] { _trayPanel, _statusPanel })
        {
            panel.Orientation = Orientation.Horizontal;
            panel.Width = horizontal ? double.NaN : cellW;
            panel.HorizontalAlignment = HorizontalAlignment.Center;
            panel.VerticalAlignment = VerticalAlignment.Center;
            panel.Margin = horizontal ? new Thickness(0) : new Thickness(0, 2, 0, 2);
        }

        var glyph = Math.Clamp(Math.Round(icon * 0.36), 13, 20);
        foreach (var button in StatusButtons().Append(_chevron).Concat(_inlineTray))
        {
            SizeButton(button, hoverMargin);
        }

        _chevronGlyph.FontSize = Math.Max(11, glyph - 3);
        _chevronGlyph.Text = edge switch
        {
            DockPosition.Left => "\uE76C",
            DockPosition.Right => "\uE76B",
            _ => "\uE70E",
        };
        foreach (var g in new[] { _networkGlyph, _volumeGlyph, _batteryGlyph })
        {
            g.FontSize = glyph;
        }

        var tray = TrayIconSize;
        foreach (var button in _inlineTray)
        {
            if (button.Children.OfType<Image>().FirstOrDefault() is { } image)
            {
                image.Width = image.Height = tray;
            }
        }
    }

    /// <summary>
    /// Enregistre l'image de chaque panneau, sans l'ouvrir (diagnostic, --capture-dock) : « base-réseau.png »…
    /// Lecture seule : aucun réglage du son ni du réseau n'est modifié.
    /// </summary>
    public void CaptureFlyouts(string basePath)
    {
        var flyouts = new List<(string Name, Func<FrameworkElement> Build, double Width)>();
        if (_host is not null)
        {
            flyouts.Add(("tray", BuildTrayFlyout, TrayListWidth + 34));
        }

        if (_showSystem)
        {
            flyouts.Add(("network", BuildNetworkFlyout, 300));
            flyouts.Add(("sound", BuildSoundFlyout, 320));
            if (_battery is { Present: true })
            {
                flyouts.Add(("battery", BuildBatteryFlyout, 290));
            }
        }

        var dpi = VisualTreeHelper.GetDpi(_trayPanel);
        foreach (var (name, build, width) in flyouts)
        {
            try
            {
                var card = CreateCard(build(), width);
                card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                card.Arrange(new Rect(card.DesiredSize));
                card.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(card.DesiredSize.Width * dpi.DpiScaleX), (int)Math.Ceiling(card.DesiredSize.Height * dpi.DpiScaleY),
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bmp.Render(card);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                var path = $"{basePath}-{name}.png";
                using (var stream = File.Create(path))
                {
                    encoder.Save(stream);
                }

                Log.Info($"[dock] panneau « {name} » enregistré : {path}");
            }
            catch (Exception ex)
            {
                Log.Error($"[dock] image du panneau « {name} »", ex);
            }
        }

        // Ces contenus ne sont pas affichés : plus de mise à jour en direct.
        _trayFlyoutIcons = null;
        _volumeSlider = null;
        _volumeValue = null;
        _muteGlyph = null;
        var icons = _host?.GetIcons() ?? new List<TrayIconData>();
        Log.Info($"[dock] zone d'état : {icons.Count} icône(s) d'application ({string.Join(", ", icons.Select(i => $"{Path.GetFileName(i.ExecutablePath ?? "?")}{(i.Guid is { } g ? "{" + g.ToString()[..8] + "}" : string.Empty)}{(IsInline(i) ? "*" : string.Empty)}{(i.Icon is null ? "?" : string.Empty)}{(IsShown(i) ? string.Empty : " (masquée)")}"))}), " +
                 $"son={(_audio.Available ? $"{Math.Round(_audio.Volume * 100)} %{(_audio.Muted ? " muet" : string.Empty)}" : "indisponible")}, " +
                 $"réseau={_network?.Current.Kind}/{(_network?.Current.Internet == true ? "internet" : "sans internet")}, batterie={(_battery is { Present: true } ? "oui" : "non")}");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UiTheme.Changed -= OnThemeChanged;
        ClosePopup();
        SetSources(false, null);
        _trayRefresh.Stop();
        _slowTimer.Stop();
        _volumeApply.Stop();
        _flyoutClose.Stop();
    }

    // ------------------------------------------------------------------ Mise en page

    private double TrayIconSize => Math.Clamp(Math.Round(_icon * 0.42), 16, 22);

    private bool Horizontal => _edge == DockPosition.Bottom;

    private IEnumerable<Grid> StatusButtons() => new[] { _networkButton, _volumeButton, _batteryButton };

    private void SizeButton(Grid button, Thickness hoverMargin)
    {
        if (Horizontal)
        {
            button.Width = Math.Round(_icon * 0.36) + 18;
            button.Height = _cellH;
        }
        else
        {
            button.Width = Math.Floor((_cellW - 2) / 2);
            button.Height = Math.Round(_icon * 0.36) + 16;
        }

        if (button.Children.Count > 0 && button.Children[0] is Border hover)
        {
            hover.Margin = Horizontal ? hoverMargin : new Thickness(1);
        }
    }

    private void UpdateVisibility()
    {
        var before = Signature();
        foreach (var b in StatusButtons())
        {
            b.Visibility = _showSystem ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_showSystem && _battery is not { Present: true })
        {
            _batteryButton.Visibility = Visibility.Collapsed;
        }

        var overflow = _host is not null && OverflowIcons().Count > 0;
        _chevron.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        _trayPanel.Visibility = _host is not null && (overflow || _inlineTray.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        _statusPanel.Visibility = _showSystem ? Visibility.Visible : Visibility.Collapsed;
        if (Signature() != before)
        {
            SizeChanged?.Invoke();
        }
    }

    private string Signature() =>
        $"{_trayPanel.Visibility}|{_chevron.Visibility}|{_inlineTray.Count}|{_statusPanel.Visibility}|{_batteryButton.Visibility}";

    // ------------------------------------------------------------------ Zone de notification

    private void OnHostIconChanged(TrayIconData icon) => ScheduleTrayRefresh();

    private void OnHostIconRemoved(string key) => ScheduleTrayRefresh();

    private void ScheduleTrayRefresh()
    {
        // Thread de la zone de notification : jamais d'attente sur l'interface.
        _dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && !_trayRefresh.IsEnabled)
            {
                _trayRefresh.Start();
            }
        });
    }

    /// <summary>Icônes système de l'Explorateur (volume, réseau, alimentation) : le dock a ses propres indicateurs.</summary>
    private static readonly HashSet<Guid> s_explorerSystemIcons = new()
    {
        new Guid("7820AE73-23E3-4229-82C1-E41CB67D5B9C"),
        new Guid("7820AE74-23E3-4229-82C1-E41CB67D5B9C"),
        new Guid("7820AE75-23E3-4229-82C1-E41CB67D5B9C"),
    };

    private List<TrayIconData> VisibleIcons() =>
        _host?.GetIcons().Where(IsShown).ToList() ?? new List<TrayIconData>();

    private static bool IsShown(TrayIconData i) =>
        !i.IsHidden && i.OwnerWindow != IntPtr.Zero && !(i.Guid is { } g && s_explorerSystemIcons.Contains(g));

    private bool IsInline(TrayIconData icon) =>
        NotifyIconPreferences.IsPromoted(_prefs, icon.ExecutablePath, icon.Id, icon.Guid) == true;

    private List<TrayIconData> OverflowIcons() => VisibleIcons().Where(i => !IsInline(i)).ToList();

    private void OnThemeChanged()
    {
        // Icônes recolorées selon le thème : reconstruites.
        _inlineKey = "?";
        RefreshTray();
    }

    private void RefreshTray(bool rereadPreferences = false)
    {
        _trayRefresh.Stop();
        if (_disposed)
        {
            return;
        }

        if (rereadPreferences || _prefs.Count == 0)
        {
            _prefs = _host is null ? new List<NotifyIconPreference>() : NotifyIconPreferences.Read();
        }

        var icons = VisibleIcons();
        var inline = icons.Where(IsInline).ToList();
        var key = string.Join("\n", inline.Select(i => $"{i.Key}|{(i.Icon is null ? 0 : RuntimeHelpers.GetHashCode(i.Icon))}|{i.Tooltip}"));
        if (key != _inlineKey)
        {
            _inlineKey = key;
            foreach (var old in _inlineTray)
            {
                _trayPanel.Children.Remove(old);
            }

            _inlineTray.Clear();
            var hoverMargin = Horizontal ? new Thickness(1, 0, 1, 2) : new Thickness(1);
            foreach (var icon in inline)
            {
                var button = CreateTrayButton(icon, TrayIconSize, inFlyout: false);
                SizeButton(button, hoverMargin);
                _inlineTray.Add(button);
                _trayPanel.Children.Add(button);
            }
        }

        // Icônes dans le panneau ouvert.
        if (_trayFlyoutIcons is not null && _popup is { IsOpen: true } && _popupOwner == "tray")
        {
            FillTrayFlyout(_trayFlyoutIcons);
        }

        // Images des icônes disparues.
        var alive = icons.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _trayImages.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            _trayImages.Remove(stale);
        }

        UpdateVisibility();
    }

    private Grid CreateTrayButton(TrayIconData icon, double size, bool inFlyout)
    {
        var image = new Image
        {
            Source = ImageFor(icon),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var tip = string.IsNullOrWhiteSpace(icon.Tooltip)
            ? Path.GetFileNameWithoutExtension(icon.ExecutablePath ?? string.Empty)
            : icon.Tooltip;
        var button = MakeButton(image, string.IsNullOrWhiteSpace(tip) ? null : tip, hoverButton: false);
        WireTrayButton(button, icon.Key, inFlyout, IsOwnIcon(icon));
        return button;
    }

    private ImageSource? ImageFor(TrayIconData icon)
    {
        // Thème clair : les icônes blanches (prévues pour la barre sombre) sont foncées pour rester lisibles.
        var dark = UiTheme.IsDark;
        if (_trayImages.TryGetValue(icon.Key, out var cached) && ReferenceEquals(cached.Source, icon.Icon) && cached.Dark == dark)
        {
            return cached.Image;
        }

        var image = IconLoader.ToImageSource(icon.Icon is { } pixels && !dark ? IconLoader.AdaptToLightBackground(pixels) : icon.Icon);
        _trayImages[icon.Key] = (icon.Icon, dark, image);
        return image;
    }

    private void WireTrayButton(Grid button, string key, bool inFlyout, bool own = false)
    {
        var lastMove = DateTime.MinValue;
        button.MouseLeftButtonDown += (_, e) =>
        {
            _flyoutClose.Stop();
            Forward(key, e.ClickCount >= 2 ? TrayMouseAction.LeftDoubleClick : TrayMouseAction.LeftDown);
            e.Handled = true;
        };
        button.MouseLeftButtonUp += (_, e) =>
        {
            Forward(key, TrayMouseAction.LeftUp);
            e.Handled = true;
            if (inFlyout)
            {
                // Fermeture après le délai du double-clic (certaines applications attendent un double-clic).
                _flyoutClose.Stop();
                _flyoutClose.Start();
            }
        };
        button.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!own)
            {
                Forward(key, TrayMouseAction.RightDown);
            }
        };
        button.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (own)
            {
                if (inFlyout && _popup is { IsOpen: true } panel)
                {
                    panel.PopupAnimation = PopupAnimation.None;
                    ClosePopup();
                }

                ShowOwnMenu(inFlyout ? _chevron : button);
                return;
            }

            if (inFlyout && _popup is { IsOpen: true } popup)
            {
                // Le menu de l'application s'ouvre une fois le panneau détruit (voir ToggleFlyout) : ouvert pendant
                // sa fermeture (fondu, capture de la souris rendue), il se refermait aussitôt.
                _afterFlyoutClosed = (key, TrayMouseAction.RightUp);
                popup.PopupAnimation = PopupAnimation.None;
                ClosePopup();
                return;
            }

            Forward(key, TrayMouseAction.RightUp);
        };
        button.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                Forward(key, TrayMouseAction.MiddleDown);
                e.Handled = true;
            }
        };
        button.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                Forward(key, TrayMouseAction.MiddleUp);
                e.Handled = true;
            }
        };
        button.MouseMove += (_, _) =>
        {
            // Certaines applications mettent à jour leur info-bulle au survol.
            if (DateTime.UtcNow - lastMove > TimeSpan.FromMilliseconds(300))
            {
                lastMove = DateTime.UtcNow;
                Forward(key, TrayMouseAction.Move);
            }
        };
    }

    private void ShowOwnMenu(UIElement target)
    {
        if (OwnMenuFactory?.Invoke() is not { } menu)
        {
            return;
        }

        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;
        menu.StaysOpen = false;
        menu.Opened += (_, _) => _ownMenuOpen = true;
        menu.Closed += (_, _) => _ownMenuOpen = false;
        menu.IsOpen = true;
    }

    private bool IsOwnIcon(TrayIconData icon) => OwnMenuFactory is not null && icon.ProcessId == (uint)Environment.ProcessId;

    private void Forward(string key, TrayMouseAction action)
    {
        var icon = _host?.GetIcons().FirstOrDefault(i => i.Key == key);
        if (icon is null)
        {
            return;
        }

        try
        {
            NotificationAreaHost.Send(icon, action);
        }
        catch (Exception ex)
        {
            Log.Debug("[notification] transmission du clic : " + ex.Message);
        }
    }

    private FrameworkElement BuildTrayFlyout()
    {
        var root = new StackPanel();
        root.Children.Add(Text("Applications en arrière-plan", 12, muted: true, margin: new Thickness(2, 0, 0, 8)));
        _trayFlyoutIcons = new StackPanel { Width = TrayListWidth };
        FillTrayFlyout(_trayFlyoutIcons);
        root.Children.Add(new ScrollViewer
        {
            Content = _trayFlyoutIcons,
            MaxHeight = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        return root;
    }

    private void FillTrayFlyout(Panel panel)
    {
        panel.Children.Clear();
        var overflow = OverflowIcons();
        if (overflow.Count == 0)
        {
            panel.Children.Add(Text("Aucune autre icône.", 13, muted: true, margin: new Thickness(2, 4, 0, 4)));
            return;
        }

        // Liste « icône + nom », par ordre alphabétique.
        foreach (var (icon, name) in overflow.Select(i => (i, TrayName(i))).OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase))
        {
            panel.Children.Add(CreateTrayRow(icon, name));
        }
    }

    private Grid CreateTrayRow(TrayIconData icon, string name)
    {
        var image = new Image
        {
            Source = ImageFor(icon),
            Width = 20,
            Height = 20,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var label = Text(name, 13, margin: new Thickness(12, 0, 0, 0));
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);

        var row = new Grid { Margin = new Thickness(10, 0, 10, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(image);
        row.Children.Add(label);

        var tip = icon.Tooltip?.Trim();
        var button = MakeButton(row, string.IsNullOrEmpty(tip) || tip == name ? null : tip, hoverButton: false);
        button.Height = 36;
        WireTrayButton(button, icon.Key, inFlyout: true, own: IsOwnIcon(icon));
        return button;
    }

    /// <summary>Nom affiché : début de l'info-bulle (« Discord - 2 mentions » → « Discord »), sinon description du programme.</summary>
    private static string TrayName(TrayIconData icon)
    {
        var tip = (icon.Tooltip ?? string.Empty).Split('\n', 2)[0].Trim();
        foreach (var separator in new[] { " - ", " – ", " — " })
        {
            var cut = tip.IndexOf(separator, StringComparison.Ordinal);
            if (cut > 0)
            {
                tip = tip[..cut].Trim();
                break;
            }
        }

        if (tip.Length > 0)
        {
            return tip;
        }

        try
        {
            if (icon.ExecutablePath is { Length: > 0 } path && File.Exists(path) &&
                System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } description)
            {
                return description;
            }
        }
        catch (Exception)
        {
            // Programme illisible : nom du fichier.
        }

        var file = Path.GetFileNameWithoutExtension(icon.ExecutablePath ?? string.Empty);
        return file.Length > 0 ? file : "Application";
    }

    // ------------------------------------------------------------------ Réseau, son, batterie : données

    private void StartSystemSources()
    {
        try
        {
            _network = new NetworkStatusMonitor();
            _network.Changed += status => _dispatcher.InvokeAsync(() => ApplyNetwork(status));
            ApplyNetwork(_network.Current);
        }
        catch (Exception ex)
        {
            Log.Warn("[réseau] indicateur indisponible : " + ex.Message);
        }

        ApplyBattery(SystemMonitor.ReadBattery());
        _audioTimer = new System.Threading.Timer(_ => PollAudio(), null, 0, 1000);
    }

    private void StopSystemSources()
    {
        _network?.Dispose();
        _network = null;
        _audioTimer?.Dispose();
        _audioTimer = null;
    }

    private void PollAudio()
    {
        // Thread de travail : les changements faits ailleurs (touches multimédia, autre application) sont repris.
        if (Interlocked.Exchange(ref _audioPolling, 1) == 1)
        {
            return;
        }

        try
        {
            var state = AudioEndpoints.GetState();
            if (state != _audio)
            {
                _dispatcher.InvokeAsync(() => ApplyAudio(state));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _audioPolling, 0);
        }
    }

    private void ApplyNetwork(NetworkStatus s)
    {
        if (_disposed)
        {
            return;
        }

        _networkGlyph.Text = NetworkGlyph(s);
        _networkButton.ToolTip = s.Kind == NetworkKind.None
            ? "Aucune connexion réseau"
            : $"{s.Name}\n{(s.Internet ? "Accès à Internet" : "Pas d'accès à Internet")}";
    }

    private void ApplyAudio(AudioState state)
    {
        if (_disposed)
        {
            return;
        }

        _audio = state;
        _volumeGlyph.Text = VolumeGlyph(state);
        _volumeGlyph.Opacity = state.Available ? 1 : 0.5;
        var percent = (int)Math.Round(state.Volume * 100);
        _volumeButton.ToolTip = !state.Available
            ? "Aucune sortie audio"
            : $"{state.DeviceName ?? "Son"}\n{(state.Muted ? "Son coupé" : $"Volume : {percent} %")}";

        if (_volumeSlider is not null && _pendingVolume is null && !_volumeSlider.IsMouseCaptureWithin)
        {
            _syncingSlider = true;
            _volumeSlider.Value = percent;
            _syncingSlider = false;
        }

        if (_volumeValue is not null && _pendingVolume is null)
        {
            _volumeValue.Text = percent.ToString(CultureInfo.CurrentCulture);
        }

        if (_muteGlyph is not null)
        {
            _muteGlyph.Text = VolumeGlyph(state);
        }
    }

    private void ApplyBattery(BatteryInfo b)
    {
        _battery = b;
        if (b.Present)
        {
            var percent = b.Percent is { } p ? (int)Math.Round(p) : (int?)null;
            _batteryGlyph.Text = BatteryGlyph(b);
            var state = b.Charging ? "en charge" : b.PluggedIn ? "branché" : "sur batterie";
            _batteryButton.ToolTip = percent is null ? $"Batterie ({state})" : $"Batterie : {percent} % ({state})";
        }

        UpdateVisibility();
    }

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (!_audio.Available)
        {
            return;
        }

        // Pas de 2 %, comme la barre des tâches de Windows.
        var target = Math.Clamp(Math.Round(_audio.Volume * 50) / 50 + (e.Delta > 0 ? 0.02 : -0.02), 0, 1);
        if (AudioEndpoints.SetVolume((float)target))
        {
            PollAudio();
        }
    }

    private void ApplyPendingVolume()
    {
        _volumeApply.Stop();
        if (_pendingVolume is not { } level)
        {
            return;
        }

        _pendingVolume = null;
        AudioEndpoints.SetVolume(level);
        ApplyAudio(_audio with { Volume = level, Muted = level > 0 ? false : _audio.Muted });
    }

    private static string NetworkGlyph(NetworkStatus s)
    {
        if (s.Kind == NetworkKind.None || !s.Internet)
        {
            return "\uF384"; // pas d'accès à Internet
        }

        return s.Kind switch
        {
            NetworkKind.Ethernet => "\uE839",
            NetworkKind.WiFi or NetworkKind.Cellular => s.SignalBars switch
            {
                >= 4 or null => "\uE701",
                3 => "\uE874",
                2 => "\uE873",
                _ => "\uE872",
            },
            _ => "\uE774",
        };
    }

    private static string VolumeGlyph(AudioState s)
    {
        if (!s.Available || s.Muted)
        {
            return "\uE74F";
        }

        return s.Volume switch
        {
            <= 0.001f => "\uE992",
            < 0.34f => "\uE993",
            < 0.67f => "\uE994",
            _ => "\uE995",
        };
    }

    private static string BatteryGlyph(BatteryInfo b)
    {
        if (b.Charging)
        {
            return "\uEA93";
        }

        var p = b.Percent ?? 100;
        return p >= 99.5 ? "\uE83F" : ((char)(0xE850 + Math.Clamp((int)(p / 10), 0, 9))).ToString();
    }

    // ------------------------------------------------------------------ Panneaux

    private FrameworkElement BuildNetworkFlyout()
    {
        var s = _network?.Refresh() ?? NetworkStatus.Disconnected;
        ApplyNetwork(s);
        var root = new StackPanel();
        var title = s.Kind == NetworkKind.None ? "Non connecté" : s.Name;
        var subtitle = s.Kind == NetworkKind.None ? "Aucune connexion réseau"
            : s.Internet ? "Connecté à Internet"
            : "Connecté, sans accès à Internet";
        root.Children.Add(Header(NetworkGlyph(s), title, subtitle, highlighted: s.Internet));

        if (s.Kind != NetworkKind.None)
        {
            var rows = DetailsGrid();
            AddDetail(rows, "Carte réseau", s.AdapterName);
            AddDetail(rows, "Adresse IPv4", s.IPv4);
            AddDetail(rows, "Vitesse", FormatSpeed(s.SpeedBitsPerSecond));
            if (s.SignalBars is { } bars)
            {
                AddDetail(rows, "Signal", $"{bars} / 5");
            }

            root.Children.Add(rows);
        }

        root.Children.Add(s.Kind is NetworkKind.WiFi or NetworkKind.None
            ? Actions(("Wi-Fi", "ms-settings:network-wifi"), ("Paramètres réseau", "ms-settings:network"))
            : Actions(("Paramètres réseau", "ms-settings:network")));
        return root;
    }

    private FrameworkElement BuildSoundFlyout()
    {
        var state = AudioEndpoints.GetState();
        ApplyAudio(state);
        var root = new StackPanel();
        var percent = (int)Math.Round(state.Volume * 100);

        var row = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        _muteGlyph = Glyph(VolumeGlyph(state), 16);
        var mute = MakeButton(_muteGlyph, state.Muted ? "Rétablir le son" : "Couper le son");
        mute.Width = 36;
        mute.Height = 36;
        mute.IsEnabled = state.Available;
        mute.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (AudioEndpoints.SetMute(!_audio.Muted))
            {
                ApplyAudio(_audio with { Muted = !_audio.Muted });
                mute.ToolTip = _audio.Muted ? "Rétablir le son" : "Couper le son";
            }
        };
        row.Children.Add(mute);

        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            SmallChange = 1,
            LargeChange = 10,
            Value = percent,
            IsEnabled = state.Available,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _volumeSlider.ValueChanged += (_, e) =>
        {
            if (_syncingSlider)
            {
                return;
            }

            _pendingVolume = (float)(e.NewValue / 100);
            if (_volumeValue is not null)
            {
                _volumeValue.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.CurrentCulture);
            }

            if (!_volumeApply.IsEnabled)
            {
                _volumeApply.Start();
            }
        };
        _volumeSlider.MouseWheel += (_, e) =>
        {
            e.Handled = true;
            _volumeSlider.Value = Math.Clamp(_volumeSlider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
        };
        Grid.SetColumn(_volumeSlider, 1);
        row.Children.Add(_volumeSlider);

        _volumeValue = Text(percent.ToString(CultureInfo.CurrentCulture), 13, weight: FontWeights.SemiBold);
        _volumeValue.HorizontalAlignment = HorizontalAlignment.Right;
        _volumeValue.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_volumeValue, 2);
        row.Children.Add(_volumeValue);
        root.Children.Add(row);

        // Sorties audio : choix de la sortie par défaut.
        var outputs = AudioEndpoints.GetOutputs();
        if (outputs.Count == 0)
        {
            root.Children.Add(Text("Aucune sortie audio active.", 12, muted: true, margin: new Thickness(2, 10, 0, 0)));
        }
        else
        {
            root.Children.Add(Text("Sortie", 12, muted: true, margin: new Thickness(2, 14, 0, 4)));
            foreach (var device in outputs)
            {
                root.Children.Add(DeviceRow(device, outputs.Count > 1));
            }
        }

        root.Children.Add(Actions(("Mélangeur de volume", "ms-settings:apps-volume"), ("Paramètres du son", "ms-settings:sound")));
        return root;
    }

    private FrameworkElement DeviceRow(AudioDevice device, bool selectable)
    {
        var grid = new Grid { MinHeight = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var check = Glyph(device.IsDefault ? "\uE73E" : string.Empty, 13);
        check.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        grid.Children.Add(check);
        var name = Text(device.Name, 13, weight: device.IsDefault ? FontWeights.SemiBold : FontWeights.Normal);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.ToolTip = device.Name;
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var row = MakeButton(grid, null);
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        ((Border)row.Children[0]).Margin = new Thickness(0, 1, 0, 1);
        if (selectable && !device.IsDefault)
        {
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (AudioEndpoints.SetDefaultOutput(device.Id))
                {
                    ReopenFlyout("sound");
                }
            };
        }
        else
        {
            row.Cursor = Cursors.Arrow;
        }

        return row;
    }

    private FrameworkElement BuildBatteryFlyout()
    {
        var b = SystemMonitor.ReadBattery();
        ApplyBattery(b);
        var root = new StackPanel();
        var percent = b.Percent is { } p ? $"{Math.Round(p)} %" : "Batterie";
        var state = b.Charging ? "En charge" : b.PluggedIn ? "Branché" : "Sur batterie";
        root.Children.Add(Header(BatteryGlyph(b), percent, state, highlighted: b.Charging || b.PluggedIn));

        var rows = DetailsGrid();
        if (!b.PluggedIn && b.RemainingSeconds is { } seconds && seconds > 0)
        {
            AddDetail(rows, "Temps restant", FormatDuration(seconds));
        }

        AddDetail(rows, "Économiseur", b.BatterySaver ? "Activé" : "Désactivé");
        root.Children.Add(rows);
        root.Children.Add(Actions(("Batterie", "ms-settings:batterysaver"), ("Alimentation", "ms-settings:powersleep")));
        return root;
    }

    // ------------------------------------------------------------------ Ouverture des panneaux

    private void WireFlyoutButton(Grid button, string owner, Func<FrameworkElement> build, double width)
    {
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleFlyout(owner, button, build, width);
        };
        button.MouseRightButtonUp += (_, e) =>
        {
            // Pas de menu du dock sur les indicateurs : même panneau qu'au clic.
            e.Handled = true;
            ToggleFlyout(owner, button, build, width);
        };
    }

    private void ToggleFlyout(string owner, FrameworkElement target, Func<FrameworkElement> build, double width)
    {
        if (_popup is { IsOpen: true } && _popupOwner == owner)
        {
            ClosePopup();
            return;
        }

        // Le clic qui vient de fermer ce panneau (clic hors du panneau) ne doit pas le rouvrir.
        if (_lastClosedOwner == owner && DateTime.UtcNow - _popupClosedAt < TimeSpan.FromMilliseconds(350))
        {
            return;
        }

        ClosePopup();
        FrameworkElement content;
        try
        {
            content = build();
        }
        catch (Exception ex)
        {
            Log.Error($"[dock] panneau « {owner} »", ex);
            return;
        }

        var card = CreateCard(content, width);
        var popup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade,
            PlacementTarget = target,
            Child = card,
            Tag = (target, build, width),
        };
        Place(popup, target, card);
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_popup, popup))
            {
                _lastClosedOwner = _popupOwner;
                _popupClosedAt = DateTime.UtcNow;
                _popup = null;
                _popupOwner = null;
                _trayFlyoutIcons = null;
                _volumeSlider = null;
                _volumeValue = null;
                _muteGlyph = null;
                ApplyPendingVolume();
            }

            if (_afterFlyoutClosed is { } pending)
            {
                _afterFlyoutClosed = null;
                _dispatcher.InvokeAsync(() => Forward(pending.Key, pending.Action), DispatcherPriority.Input);
            }
        };
        _popup = popup;
        _popupOwner = owner;
        popup.IsOpen = true;
    }

    private void ReopenFlyout(string owner)
    {
        if (_popup is not { Tag: ValueTuple<FrameworkElement, Func<FrameworkElement>, double> info } || _popupOwner != owner)
        {
            return;
        }

        ClosePopup();
        _lastClosedOwner = null;
        ToggleFlyout(owner, info.Item1, info.Item2, info.Item3);
    }

    private void ClosePopup()
    {
        _flyoutClose.Stop();
        if (_popup is { } popup)
        {
            popup.IsOpen = false;
        }
    }

    private void Place(Popup popup, FrameworkElement target, FrameworkElement card)
    {
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = card.DesiredSize;
        switch (_edge)
        {
            case DockPosition.Left:
                popup.Placement = PlacementMode.Right;
                popup.HorizontalOffset = FlyoutGap - ShadowRoom;
                popup.VerticalOffset = (target.ActualHeight - size.Height) / 2;
                break;
            case DockPosition.Right:
                popup.Placement = PlacementMode.Left;
                popup.HorizontalOffset = ShadowRoom - FlyoutGap;
                popup.VerticalOffset = (target.ActualHeight - size.Height) / 2;
                break;
            default:
                popup.Placement = PlacementMode.Top;
                popup.HorizontalOffset = (target.ActualWidth - size.Width) / 2;
                popup.VerticalOffset = ShadowRoom - FlyoutGap;
                break;
        }
    }

    private static FrameworkElement CreateCard(FrameworkElement content, double width)
    {
        var dark = UiTheme.IsDark;
        var background = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0xF5, 0x1E, 0x20, 0x2A) : Color.FromArgb(0xF8, 0xF8, 0xF9, 0xFC)));
        var root = new Grid { Margin = new Thickness(ShadowRoom), Width = width };

        // L'ombre est portée par un fond séparé : le texte reste net (pas d'effet sur le contenu).
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = background,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Direction = 270, Opacity = dark ? 0.5 : 0.22 },
        });
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Freeze(new SolidColorBrush(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x10, 0x14, 0x20))),
            Padding = new Thickness(16, 14, 16, 14),
            Child = content,
        };
        root.Children.Add(card);
        root.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        root.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        TextElement.SetFontSize(root, 13);
        root.UseLayoutRounding = true;
        return root;
    }

    // ------------------------------------------------------------------ Éléments communs

    private static Grid MakeButton(UIElement content, string? tooltip, bool hoverButton = true)
    {
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0 };
        hover.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        var button = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        if (tooltip is not null)
        {
            button.ToolTip = tooltip;
        }

        button.Children.Add(hover);
        button.Children.Add(content);
        button.MouseEnter += (_, _) => hover.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        button.MouseLeave += (_, _) => hover.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        if (hoverButton)
        {
            ToolTipService.SetInitialShowDelay(button, 500);
        }

        return button;
    }

    private static TextBlock Glyph(string glyph, double size)
    {
        var t = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return t;
    }

    private static TextBlock Text(string text, double size, bool muted = false, FontWeight? weight = null, Thickness? margin = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = margin ?? new Thickness(0),
        };
        if (muted)
        {
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        }

        return t;
    }

    /// <summary>En-tête d'un panneau : pastille avec l'icône, titre et état.</summary>
    private static FrameworkElement Header(string glyph, string title, string subtitle, bool highlighted)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0) };
        badge.SetResourceReference(Border.BackgroundProperty, highlighted ? "AccentBrush" : "SurfaceAltBrush");
        var icon = Glyph(glyph, 18);
        icon.SetResourceReference(TextBlock.ForegroundProperty, highlighted ? "AccentTextBrush" : "TextBrush");
        badge.Child = icon;
        grid.Children.Add(badge);

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = Text(title, 15, weight: FontWeights.SemiBold);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplayFont");
        titles.Children.Add(t);
        titles.Children.Add(Text(subtitle, 12, muted: true));
        Grid.SetColumn(titles, 1);
        grid.Children.Add(titles);
        return grid;
    }

    private static Grid DetailsGrid()
    {
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static void AddDetail(Grid grid, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = Text(label, 12, muted: true, margin: new Thickness(0, 3, 14, 3));
        Grid.SetRow(l, row);
        grid.Children.Add(l);
        var v = Text(value, 12, margin: new Thickness(0, 3, 0, 3));
        v.TextTrimming = TextTrimming.CharacterEllipsis;
        v.TextWrapping = TextWrapping.NoWrap;
        v.ToolTip = value;
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
    }

    /// <summary>Boutons en bas d'un panneau, qui ouvrent une page des Paramètres de Windows.</summary>
    private FrameworkElement Actions(params (string Label, string Uri)[] actions)
    {
        var grid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        for (var i = 0; i < actions.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var (label, uri) = actions[i];
            var button = new Button
            {
                Content = label,
                Padding = new Thickness(10, 6, 10, 6),
                FontSize = 12,
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == actions.Length - 1 ? 0 : 4, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            button.Click += (_, _) =>
            {
                ClosePopup();
                DockApps.Launch(uri);
            };
            Grid.SetColumn(button, i);
            grid.Children.Add(button);
        }

        return grid;
    }

    private static string? FormatSpeed(long? bitsPerSecond)
    {
        if (bitsPerSecond is not { } bps || bps <= 0)
        {
            return null;
        }

        var c = CultureInfo.CurrentCulture;
        return bps >= 1_000_000_000
            ? $"{(bps / 1e9).ToString(bps % 1_000_000_000 == 0 ? "0" : "0.#", c)} Gbit/s"
            : $"{(bps / 1e6).ToString(bps % 1_000_000 == 0 ? "0" : "0.#", c)} Mbit/s";
    }

    private static string FormatDuration(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : $"{t.Minutes} min";
    }

    private static T Freeze<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
