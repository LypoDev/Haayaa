using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Theme;
using Haayaa.Core.Widgets;
using Haayaa.Native.Interop;

namespace Haayaa.Host.UI;

/// <summary>Thème (clair/sombre, accent) des fenêtres WPF de l'application.</summary>
public static class UiTheme
{
    private static readonly Uri DarkPalette = new("pack://application:,,,/Haayaa;component/UI/Theme/Palette.Dark.xaml");
    private static readonly Uri LightPalette = new("pack://application:,,,/Haayaa;component/UI/Theme/Palette.Light.xaml");

    public static bool IsDark { get; private set; } = true;

    /// <summary>Le thème des fenêtres a changé.</summary>
    public static event Action? Changed;

    /// <summary>Applique la palette claire ou sombre et la couleur d'accent à toutes les fenêtres.</summary>
    public static void Apply(bool dark, Rgb accent)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var palette = new ResourceDictionary { Source = dark ? DarkPalette : LightPalette };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > 0)
        {
            merged[0] = palette;
        }
        else
        {
            merged.Insert(0, palette);
        }

        var text = ColorPalette.ReadableTextOn(accent);
        var hover = dark ? accent.Mix(ColorPalette.White, 0.14) : accent.Mix(ColorPalette.Black, 0.12);
        app.Resources["AccentBrush"] = Freeze(new SolidColorBrush(ToColor(accent)));
        app.Resources["AccentHoverBrush"] = Freeze(new SolidColorBrush(ToColor(hover)));
        app.Resources["AccentTextBrush"] = Freeze(new SolidColorBrush(ToColor(text)));

        var changed = IsDark != dark;
        IsDark = dark;
        foreach (Window w in app.Windows)
        {
            WindowTheme.Apply(w);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}

/// <summary>Barre de titre sombre/claire et coins arrondis (DWM) pour les fenêtres de l'application.</summary>
public static class WindowTheme
{
    public static void Apply(Window window)
    {
        if (window.IsLoaded || new WindowInteropHelper(window).Handle != IntPtr.Zero)
        {
            ApplyNow(window);
        }
        else
        {
            window.SourceInitialized -= OnSourceInitialized;
            window.SourceInitialized += OnSourceInitialized;
        }
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window w)
        {
            ApplyNow(w);
        }
    }

    private static void ApplyNow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (window.AllowsTransparency)
            {
                // Fenêtre transparente (dock, barre d'outils d'édition, panneau d'ajout) : sa forme visible est
                // dessinée par WPF, plus petite que la fenêtre (place pour la loupe, l'ombre…). Des coins arrondis
                // DWM y ajouteraient un cadre gris autour de la zone invisible (constaté sur le dock).
                var none = Dwmapi.DWMWCP_DONOTROUND;
                Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_WINDOW_CORNER_PREFERENCE, ref none, sizeof(int));
                var noBorder = Dwmapi.DWMWA_COLOR_NONE;
                Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
                return;
            }

            var dark = UiTheme.IsDark ? 1 : 0;
            Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            var corner = Dwmapi.DWMWCP_ROUND;
            Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch (Exception ex)
        {
            Log.Debug("[ui] attributs DWM : " + ex.Message);
        }
    }
}

/// <summary>Icônes des widgets (fichier « icon » du manifest : PNG, JPEG, BMP ou ICO).</summary>
public static class WidgetIcons
{
    private static readonly Dictionary<string, ImageSource?> s_cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Load(WidgetPackage package)
    {
        var icon = package.Manifest.Icon;
        if (string.IsNullOrWhiteSpace(icon))
        {
            return null;
        }

        var file = package.ResolveFile(icon);
        if (file is null || Path.GetExtension(file).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
        if (s_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        ImageSource? image = null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(file);
            bi.DecodePixelWidth = 128;
            bi.EndInit();
            bi.Freeze();
            image = bi;
        }
        catch (Exception ex)
        {
            Log.Debug($"[ui] icône illisible ({file}) : {ex.Message}");
        }

        s_cache[key] = image;
        return image;
    }
}
