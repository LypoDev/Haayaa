using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Haayaa.Core.IO;
using Haayaa.Core.Layout;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Widgets;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Essai de la galerie (Haayaa.exe --widget-tests) : un widget venu d'une galerie factice est mis à jour pendant qu'il est
/// affiché, sans fenêtre et sans recharger ses voisins ; une version qui demande une nouvelle autorisation attend l'utilisateur.
/// </summary>
internal sealed class GalleryUpdateTest
{
    private const string WidgetId = "haayaa.diagnostics.galerie";

    private readonly AppHost _app;
    private readonly Action<string, bool, string?> _check;

    public GalleryUpdateTest(AppHost app, Action<string, bool, string?> check)
    {
        _app = app;
        _check = check;
    }

    public static string GalleryDir(AppHost app) => Path.Combine(app.Paths.CacheDir, "galerie-de-test");

    public async Task RunAsync(MonitorHost host)
    {
        Directory.CreateDirectory(GalleryDir(_app));
        _app.Widgets.Attach(_app.WidgetServices!);

        // Emplacement gardé par la disposition alors que le widget n'est pas encore installé.
        _app.Layout.Add(host.Key, new WidgetPlacement { InstanceId = "essai-galerie", WidgetId = WidgetId, X = 40, Y = 40, Width = 200, Height = 120 });
        var neighbour = _app.Widgets.AddWidget("haayaa.clock", host)!;
        await ReadyAsync(() => neighbour);
        await neighbour.CoreWebView2!.ExecuteScriptAsync("window.__temoin = 'intact'");

        Publish("1.0.0", "storage");
        await _app.Gallery.LoadAsync(again: true);
        var offered = _app.Gallery.Available.SingleOrDefault(w => w.Id == WidgetId);
        _check("widget proposé par la galerie", offered is not null, null);

        // Première installation : l'utilisateur accepte les autorisations (boîte de dialogue non affichée ici).
        _app.Permissions.SetDecisions(WidgetId, new Dictionary<string, bool> { ["storage"] = true });
        using (var staged = _app.Installer.Stage(Path.Combine(GalleryDir(_app), offered!.Package)))
        {
            _app.Installer.Commit(staged, fromGallery: true);
        }

        _check("installé, il prend la place qui l'attendait", await ShowsAsync("1.0.0"), Describe());
        _check("plus proposé une fois installé", _app.Gallery.Available.All(w => w.Id != WidgetId), null);

        Publish("1.1.0", "storage");
        await _app.Gallery.UpdateInstalledAsync();
        _check("mis à jour pendant qu'il est affiché", await ShowsAsync("1.1.0"), Describe());
        _check("les autres widgets ne sont pas rechargés", await neighbour.CoreWebView2!.ExecuteScriptAsync("window.__temoin") == "\"intact\"", null);

        Publish("1.2.0", "storage", "network");
        await _app.Gallery.UpdateInstalledAsync();
        _check("nouvelle autorisation : la mise à jour attend l'utilisateur", await ShowsAsync("1.1.0"), Describe());
        _check("et reste proposée dans les réglages", _app.Gallery.UpdateFor(_app.Catalog.Find(WidgetId)!)?.Manifest.Version == "1.2.0", null);

        _app.Installer.Uninstall(WidgetId);
        _check("désinstallé, il quitte le bureau", Instance is null && _app.Widgets.CountInstances(WidgetId) == 0, null);
        _app.Widgets.RemoveWidget(neighbour.InstanceId);
    }

    private WidgetHost? Instance => _app.Widgets.Find("essai-galerie");

    private string Describe() => $"version {Instance?.Package.Manifest.Version ?? "aucune"}, état {Instance?.State.ToString() ?? "absent"}";

    /// <summary>Vrai si le widget affiche cette version dans les quinze secondes.</summary>
    private async Task<bool> ShowsAsync(string version) =>
        await ReadyAsync(() => Instance) && await Instance!.CoreWebView2!.ExecuteScriptAsync("document.title") == $"\"{version}\"";

    private static async Task<bool> ReadyAsync(Func<WidgetHost?> widget)
    {
        await Task.Delay(300); // un rechargement demandé à l'instant doit avoir commencé
        for (var end = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < end; await Task.Delay(100))
        {
            if (widget() is { State: WidgetHostState.Ready, CoreWebView2: not null })
            {
                return true;
            }
        }

        return false;
    }

    private void Publish(string version, params string[] permissions)
    {
        var manifest = new { id = WidgetId, name = "Essai de la galerie", version, permissions, defaultSize = new { width = 200, height = 120 } };
        var package = $"essai-{version}.zip";
        var path = Path.Combine(GalleryDir(_app), package);
        File.Delete(path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(zip, "manifest.json", JsonSerializer.Serialize(manifest));
            Write(zip, "index.html", $"<!DOCTYPE html><title>{version}</title><body>{version}</body>");
        }

        var widget = new { manifest, package, size = new FileInfo(path).Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) };
        File.WriteAllText(Path.Combine(GalleryDir(_app), "index.json"), JsonSerializer.Serialize(new { format = 1, widgets = new[] { widget } }, JsonDefaults.Files));

        static void Write(ZipArchive zip, string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }
}
