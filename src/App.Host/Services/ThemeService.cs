using System.Text.Json.Nodes;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Core.Theme;
using Haayaa.Native.Windows;
using Microsoft.Win32;

namespace Haayaa.Host.Services;

/// <summary>
/// Thème commun des widgets : clair/sombre, couleur d'accent (choisie, Windows ou fond d'écran),
/// teinte et opacité des cartes, rayon, flou. Les couleurs issues du fond d'écran ne sont transmises
/// qu'aux widgets ayant la permission « theme.read ».
/// </summary>
public sealed class ThemeService : IDisposable
{
    private static readonly Rgb DarkBase = new(18, 20, 29);
    private static readonly Rgb LightBase = new(247, 248, 252);
    private static readonly Rgb DefaultAccent = new(124, 140, 255);

    private readonly SettingsStore _settings;
    private readonly WallpaperService _wallpaper;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    public ThemeService(SettingsStore settings, WallpaperService wallpaper, MessageWindow messageWindow)
    {
        _settings = settings;
        _wallpaper = wallpaper;
        SystemAccent = ReadSystemAccent();
        SystemDark = ReadSystemDark();

        messageWindow.SettingChanged += (_, area) =>
        {
            if (area is "ImmersiveColorSet" or "WindowsThemeElement")
            {
                RefreshSystem();
            }
        };
        _wallpaper.Changed += () => Changed?.Invoke();
        _settings.Changed += _ => Changed?.Invoke();

        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += (_, _) =>
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshSystem);
        }
        catch (Exception ex)
        {
            Log.Debug("[thème] UISettings indisponible : " + ex.Message);
        }
    }

    /// <summary>Le thème effectif a changé (thread UI).</summary>
    public event Action? Changed;

    public Rgb SystemAccent { get; private set; }

    public bool SystemDark { get; private set; }

    public AppearanceSettings Appearance => _settings.Current.Appearance;

    /// <summary>Thème sombre effectif.</summary>
    public bool IsDark => Appearance.Theme switch
    {
        ThemeMode.Dark => true,
        ThemeMode.Light => false,
        _ => SystemDark,
    };

    /// <summary>Couleur d'accent du fond d'écran (si exploitable).</summary>
    public Rgb? WallpaperAccent => ColorPalette.PickAccent(_wallpaper.PrimaryPalette);

    /// <summary>Accent effectif, avec ou sans accès aux couleurs du fond d'écran.</summary>
    public Rgb GetAccent(bool wallpaperAccess)
    {
        Rgb accent;
        if (Rgb.TryParse(Appearance.AccentColor, out var custom))
        {
            accent = custom;
        }
        else if (Appearance.UseWallpaperColors && wallpaperAccess && WallpaperAccent is { } wp)
        {
            accent = wp;
        }
        else
        {
            accent = SystemAccent;
        }

        return ColorPalette.AdjustAccent(accent, IsDark);
    }

    /// <summary>Teinte du fond des cartes.</summary>
    public Rgb GetTint(bool wallpaperAccess)
    {
        var baseColor = IsDark ? DarkBase : LightBase;
        if (Appearance.UseWallpaperColors && wallpaperAccess && _wallpaper.PrimaryPalette.Count > 0)
        {
            var dominant = _wallpaper.PrimaryPalette[0].Color;
            var (h, s, _) = dominant.ToHsl();
            var tinted = Rgb.FromHsl(h, Math.Min(0.45, s), IsDark ? 0.16 : 0.93);
            return baseColor.Mix(tinted, IsDark ? 0.55 : 0.45);
        }

        return baseColor;
    }

    /// <summary>Partie « theme » de l'état envoyé à un widget.</summary>
    public JsonObject BuildThemeJson(bool wallpaperAccess)
    {
        var dark = IsDark;
        var accent = GetAccent(wallpaperAccess);
        var palette = new JsonArray();
        if (wallpaperAccess)
        {
            foreach (var (color, _) in _wallpaper.PrimaryPalette)
            {
                palette.Add(color.ToHex());
            }
        }

        return new JsonObject
        {
            ["mode"] = dark ? "dark" : "light",
            ["accent"] = accent.ToHex(),
            ["accentText"] = ColorPalette.ReadableTextOn(accent).ToHex(),
            ["tint"] = GetTint(wallpaperAccess).ToHex(),
            ["text"] = dark ? "#f3f4f8" : "#14161e",
            ["textMuted"] = dark ? "#a9aec3" : "#5d6274",
            ["cardOpacity"] = Math.Round(Appearance.CardOpacity, 2),
            ["radius"] = Appearance.CornerRadius,
            ["blur"] = Appearance.Blur,
            ["shadow"] = Appearance.Shadow,
            ["useWallpaperColors"] = Appearance.UseWallpaperColors && wallpaperAccess,
            ["palette"] = palette,
        };
    }

    /// <summary>Réponse de <c>theme.get</c> (permission theme.read).</summary>
    public JsonObject BuildThemeReadResult()
    {
        var result = BuildThemeJson(wallpaperAccess: true);
        var weights = new JsonArray();
        foreach (var (color, weight) in _wallpaper.PrimaryPalette)
        {
            weights.Add(new JsonObject { ["color"] = color.ToHex(), ["weight"] = Math.Round(weight, 3) });
        }

        result["wallpaper"] = new JsonObject
        {
            ["available"] = _wallpaper.PrimaryPalette.Count > 0,
            ["accent"] = WallpaperAccent?.ToHex(),
            ["colors"] = weights,
        };
        result["systemAccent"] = SystemAccent.ToHex();
        return result;
    }

    private void RefreshSystem()
    {
        var accent = ReadSystemAccent();
        var dark = ReadSystemDark();
        if (accent != SystemAccent || dark != SystemDark)
        {
            SystemAccent = accent;
            SystemDark = dark;
            Log.Info($"[thème] Windows : {(dark ? "sombre" : "clair")}, accent {accent.ToHex()}");
            Changed?.Invoke();
        }
    }

    private Rgb ReadSystemAccent()
    {
        try
        {
            var ui = _uiSettings ?? new Windows.UI.ViewManagement.UISettings();
            var c = ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            return new Rgb(c.R, c.G, c.B);
        }
        catch (Exception)
        {
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                return new Rgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
            }
        }
        catch (Exception)
        {
        }

        return DefaultAccent;
    }

    private static bool ReadSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int light)
            {
                return light == 0;
            }
        }
        catch (Exception)
        {
        }

        return true;
    }

    public void Dispose()
    {
        _uiSettings = null;
    }
}
