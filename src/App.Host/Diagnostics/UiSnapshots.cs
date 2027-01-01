using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Widgets;
using Haayaa.Host.Launcher;
using Haayaa.Host.UI;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Rendu hors écran des fenêtres de l'application en PNG (Haayaa.exe --render-ui &lt;dossier&gt;) :
/// permet de vérifier leur apparence sans les afficher.
/// </summary>
public static class UiSnapshots
{
    private static readonly string[] s_settingsPages = { "General", "Appearance", "Widgets", "Edit", "Dock", "Calendars", "About" };

    /// <summary>Galerie d'exemple du rendu : rien n'est demandé à Internet.</summary>
    private const string SampleGallery = """
        {
          "format": 1,
          "widgets": [
            {
              "manifest": { "id": "haayaa.hue", "name": "Philips Hue", "version": "1.0.0", "author": "Haayaa", "category": "Lumières",
                            "description": "Vos lumières Philips Hue : allumage, luminosité, scènes, et synchronisation avec la musique, les jeux ou les vidéos (Hue Sync).",
                            "permissions": ["hue", "storage"], "minAppVersion": "0.1.4" },
              "package": "haayaa.hue-1.0.0.zip", "size": 8793, "sha256": "0000000000000000000000000000000000000000000000000000000000000000"
            },
            {
              "manifest": { "id": "exemple.radio", "name": "Exemple à venir", "version": "1.0.0", "author": "Haayaa", "category": "Musique",
                            "description": "Un widget qui demande une version de Haayaa plus récente que celle installée.",
                            "permissions": ["network"], "minAppVersion": "99.0" },
              "package": "exemple.radio-1.0.0.zip", "size": 2621440, "sha256": "0000000000000000000000000000000000000000000000000000000000000000"
            }
          ]
        }
        """;

    public static string GalleryDir(AppHost app) => Path.Combine(app.Paths.CacheDir, "galerie-exemple");

    /// <summary>
    /// Galerie d'exemple, et agenda d'exemple pour le rendu de Réglages › Agendas (dossier de données isolé du rendu ; ajouté
    /// une seule fois).
    /// </summary>
    public static async Task SeedAsync(AppHost app)
    {
        Directory.CreateDirectory(GalleryDir(app));
        await File.WriteAllTextAsync(Path.Combine(GalleryDir(app), "index.json"), SampleGallery);
        await app.Gallery.LoadAsync();

        if (app.Calendars.Sources.Count > 0)
        {
            return;
        }

        var today = DateTime.Today.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(app.Paths.CacheDir, "agenda-exemple.ics");
        try
        {
            await File.WriteAllTextAsync(path, string.Join("\r\n",
                "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Haayaa//Rendu//FR", "X-WR-CALNAME:Agenda d'exemple",
                "BEGIN:VEVENT", "UID:exemple-1", "SUMMARY:Exemple", $"DTSTART:{today}T090000", "DURATION:PT1H", "END:VEVENT",
                "BEGIN:VEVENT", "UID:exemple-2", "SUMMARY:Exemple hebdomadaire", $"DTSTART:{today}T140000", "RRULE:FREQ=WEEKLY", "END:VEVENT",
                "END:VCALENDAR", string.Empty));
            await app.Calendars.ImportAsync(path);
        }
        catch (Exception ex)
        {
            Log.Warn("[rendu] agenda d'exemple non importé", ex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static void RenderAll(AppHost app, string directory)
    {
        Directory.CreateDirectory(directory);
        LauncherService? launcher = null;
        foreach (var dark in new[] { true, false })
        {
            UiTheme.Apply(dark, dark ? new Core.Theme.Rgb(124, 140, 255) : new Core.Theme.Rgb(79, 91, 213));
            var suffix = dark ? "dark" : "light";
            var backdrop = dark ? Color.FromRgb(0x2B, 0x3A, 0x4A) : Color.FromRgb(0x9A, 0xB4, 0xC8);

            Try("permission-dialog", suffix, directory, () =>
            {
                var sample = WidgetPackage.Load(Path.Combine(app.Paths.RuntimeDir, "diagnostics", "selftest-refused"), isBuiltIn: false);
                var dialog = new PermissionDialog(sample, isInstall: true);
                dialog.Choices[1].Granted = false;
                return dialog;
            });

            foreach (var page in s_settingsPages)
            {
                Try("settings-" + page.ToLowerInvariant(), suffix, directory, () => new SettingsWindow(app, page));
            }

            Try("settings-widgets-available", suffix, directory, () =>
            {
                var settings = new SettingsWindow(app, "Widgets");
                settings.ShowAvailableWidgets();
                return settings;
            });

            Try("welcome", suffix, directory, () => new WelcomeWindow(app));

            foreach (var available in new[] { false, true })
            {
                Try(available ? "add-panel-available" : "add-panel", suffix, directory, () =>
                {
                    var panel = new AddWidgetPanel(app.Gallery);
                    panel.SetItems(app.CatalogItems());
                    if (available)
                    {
                        panel.ShowAvailable();
                    }

                    return panel;
                }, backdrop);
            }

            Try("edit-toolbar", suffix, directory, () =>
            {
                var toolbar = new EditToolbar();
                toolbar.Update(snap: true, canUndo: true, undoName: "Horloge");
                return toolbar;
            }, backdrop);

            // Lanceur (fond acrylique de Windows simulé par une couleur unie).
            var acrylic = dark ? Color.FromRgb(0x2A, 0x2D, 0x33) : Color.FromRgb(0xEE, 0xF0, 0xF3);
            launcher ??= CreateSnapshotLauncher(app, directory);
            foreach (var (view, allApps, query) in new[] { ("home", false, (string?)null), ("all", true, null), ("search", false, "pa") })
            {
                Try("launcher-" + view, suffix, directory, () =>
                {
                    var window = new LauncherWindow(launcher);
                    window.PrepareSnapshot(allApps, query, 1.5);
                    return window;
                }, acrylic);
            }
        }

        launcher?.Dispose();
    }

    private static LauncherService CreateSnapshotLauncher(AppHost app, string directory)
    {
        // Accueil par défaut composé dans le dossier de rendu (le launcher.json de l'utilisateur n'est pas touché).
        var path = Path.Combine(directory, "launcher-snapshot.json");
        File.Delete(path);
        var launcher = new LauncherService(app, path) { SynchronousIcons = true };
        launcher.LoadAppsNow();
        Log.Info($"[rendu] lanceur : {launcher.Apps.Count} application(s), {launcher.Layout.Pinned.Count} épingle(s), {launcher.Layout.Groups.Count} groupe(s)");
        return launcher;
    }

    private static void Try(string name, string suffix, string directory, Func<Window> factory, Color? background = null)
    {
        try
        {
            Render(factory(), Path.Combine(directory, $"{name}-{suffix}.png"), background: background);
        }
        catch (Exception ex)
        {
            Log.Error($"[rendu] {name} : échec", ex);
        }
    }

    /// <summary>Rend le contenu d'une fenêtre (sans l'afficher) dans un fichier PNG.</summary>
    public static void Render(Window window, string path, double scale = 1.5, Color? background = null)
    {
        var sizeToWidth = window.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight;
        var sizeToHeight = window.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight;
        var width = sizeToWidth || double.IsNaN(window.Width) ? double.PositiveInfinity : window.Width;
        var height = sizeToHeight || double.IsNaN(window.Height) ? double.PositiveInfinity : window.Height;

        var content = (UIElement)window.Content;
        window.Content = null;
        var root = new Border
        {
            Background = background is { } bg ? new SolidColorBrush(bg) : window.Background,
            Child = content,
        };
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
        root.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(TextElement.FontSizeProperty, window.FontSize);
        root.SetValue(TextElement.ForegroundProperty, window.Foreground);
        root.Resources.MergedDictionaries.Add(window.Resources);

        root.Measure(new Size(width, height));
        var desired = root.DesiredSize;
        var finalWidth = double.IsInfinity(width) ? Math.Min(desired.Width, 2400) : width;
        var finalHeight = double.IsInfinity(height) ? Math.Min(desired.Height, 2400) : height;
        root.Measure(new Size(finalWidth, finalHeight));
        root.Arrange(new Rect(0, 0, finalWidth, finalHeight));
        root.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(finalWidth * scale), (int)Math.Ceiling(finalHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        Log.Info($"[rendu] {path}");
        window.Close();
    }
}
