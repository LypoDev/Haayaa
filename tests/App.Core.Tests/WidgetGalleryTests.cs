using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haayaa.Core.IO;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public sealed class WidgetGalleryTests : IDisposable
{
    private const string NoHash = "0000000000000000000000000000000000000000000000000000000000000000";

    private readonly TempDir _temp = new();
    private readonly string _gallery;
    private readonly WidgetCatalog _catalog;
    private readonly WidgetInstaller _installer;

    public WidgetGalleryTests()
    {
        _gallery = _temp.Combine("galerie");
        Directory.CreateDirectory(_gallery);
        _catalog = new WidgetCatalog(_temp.Combine("integres"), _temp.Combine("installes"));
        _catalog.Reload();
        _installer = new WidgetInstaller(_catalog, _temp.Combine("installes"), _temp.Combine("temp"));
    }

    public void Dispose() => _temp.Dispose();

    private string Downloads => _temp.Combine("telechargements");

    /// <summary>Publie un widget dans la galerie d'essai, comme build/gallery.ps1.</summary>
    private void Publish(string id, string version, string content = "contenu", string? minAppVersion = null)
    {
        var manifest = TestData.Manifest(m =>
        {
            m.Id = id;
            m.Name = id;
            m.Version = version;
            m.MinAppVersion = minAppVersion;
        });
        var folder = TestData.WriteWidget(_temp.Combine("sources", id + version), manifest, ("page.js", content));
        var package = $"{id}-{version}.zip";
        var zip = Path.Combine(_gallery, package);
        File.Delete(zip);
        ZipFile.CreateFromDirectory(folder, zip);
        WriteIndex(new
        {
            manifest,
            package,
            size = new FileInfo(zip).Length,
            sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip))),
        });
    }

    private void WriteIndex(params object[] widgets) =>
        File.WriteAllText(Path.Combine(_gallery, "index.json"), JsonSerializer.Serialize(new { format = 1, widgets }, JsonDefaults.Files));

    private static IReadOnlyList<GalleryWidget> Parse(string json) => WidgetGallery.Parse(Encoding.UTF8.GetBytes(json));

    private async Task<WidgetPackage> Install(WidgetGallery gallery)
    {
        var widget = Assert.Single(await gallery.LoadAsync());
        using var staged = _installer.Stage(await gallery.DownloadAsync(widget, Downloads));
        return _installer.Commit(staged, fromGallery: true);
    }

    // ------------------------------------------------------------------ Liste

    [Fact]
    public async Task Load_ListsTheWidgets()
    {
        Publish("auteur.radio", "1.2.0");
        using var gallery = new WidgetGallery(_gallery);
        var widget = Assert.Single(await gallery.LoadAsync());
        Assert.Equal(("auteur.radio", "1.2.0", true), (widget.Id, widget.Manifest.Version, widget.IsSupported));
    }

    [Fact]
    public void Parse_SkipsInvalidWidgets_KeepsTheOthers()
    {
        static string Entry(string id, string package, string hash = NoHash, long size = 10) =>
            $$"""{"manifest":{"id":"{{id}}","name":"Nom","version":"1.0.0"},"package":"{{package}}","size":{{size}},"sha256":"{{hash}}"}""";
        var widgets = Parse($$"""
            {"format":1,"widgets":[
              {{Entry("bon.widget", "bon.widget-1.0.0.zip")}},
              {{Entry("bon.widget", "bon.widget-0.9.0.zip")}},
              {{Entry("Mauvais Identifiant", "a.zip")}},
              {{Entry("chemin.interdit", "../../secret.zip")}},
              {{Entry("adresse.interdite", "https://ailleurs.example/a.zip")}},
              {{Entry("sans.empreinte", "a.zip", hash: "abc")}},
              {{Entry("trop.gros", "a.zip", size: 999999999)}},
              {"manifest":null,"package":"a.zip"},
              "texte"
            ]}
            """);
        Assert.Equal("bon.widget-1.0.0.zip", Assert.Single(widgets).Package);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>404</html>")]
    [InlineData("{}")]
    [InlineData("""{"format":2,"widgets":[]}""")]
    public void Parse_UnreadableList_IsExplained(string json) => Assert.Throws<WidgetGalleryException>(() => Parse(json));

    [Fact]
    public async Task WidgetForANewerHaayaa_IsListedButNotSupported()
    {
        Publish("auteur.futur", "1.0.0", minAppVersion: "99.0");
        using var gallery = new WidgetGallery(_gallery);
        var widget = Assert.Single(await gallery.LoadAsync());
        Assert.False(widget.IsSupported);
        Assert.Equal("99.0", widget.Manifest.MinAppVersion);
    }

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("1.0.0", "1.0.0-beta.1", true)]
    [InlineData("1.0.0-beta.1", "1.0.0", false)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.1", true)]
    public void IsNewerThan_ComparesVersions(string offered, string installed, bool expected)
    {
        var widget = new GalleryWidget(TestData.Manifest(m => m.Version = offered), "a.zip", 1, NoHash);
        Assert.Equal(expected, widget.IsNewerThan(TestData.Manifest(m => m.Version = installed)));
    }

    // ------------------------------------------------------------------ Téléchargement

    [Fact]
    public async Task Install_ThenUpdate_FromTheGallery()
    {
        Publish("auteur.radio", "1.0.0", "ancien");
        using var gallery = new WidgetGallery(_gallery);
        var installed = await Install(gallery);
        Assert.True(installed.IsFromGallery);
        Assert.Equal("ancien", File.ReadAllText(installed.ResolveFile("/page.js")!));

        Publish("auteur.radio", "1.1.0", "nouveau");
        var update = Assert.Single(await gallery.LoadAsync());
        Assert.True(update.IsNewerThan(installed.Manifest));
        installed = await Install(gallery);
        Assert.Equal(("1.1.0", "nouveau"), (installed.Manifest.Version, File.ReadAllText(installed.ResolveFile("/page.js")!)));
    }

    [Theory]
    [InlineData(false)] // même taille, autre contenu
    [InlineData(true)] // plus gros qu'annoncé
    public async Task Download_AlteredPackage_IsRefusedAndDeleted(bool bigger)
    {
        Publish("auteur.radio", "1.0.0");
        using var gallery = new WidgetGallery(_gallery);
        var widget = Assert.Single(await gallery.LoadAsync());
        var bytes = File.ReadAllBytes(Path.Combine(_gallery, widget.Package));
        bytes[40] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(_gallery, widget.Package), bigger ? bytes.Concat(new byte[100]).ToArray() : bytes);

        await Assert.ThrowsAsync<WidgetGalleryException>(() => gallery.DownloadAsync(widget, Downloads));
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public async Task Http_UsesTheGalleryAddress_AndExplainsFailures()
    {
        Publish("auteur.radio", "1.0.0");
        var server = new FolderHandler(_gallery);
        using var gallery = new WidgetGallery("https://galerie.example/widgets", server);
        var widget = Assert.Single(await gallery.LoadAsync());
        File.Delete(await gallery.DownloadAsync(widget, Downloads));
        Assert.Equal(new[] { "https://galerie.example/widgets/index.json", "https://galerie.example/widgets/auteur.radio-1.0.0.zip" }, server.Requests);

        server.Status = HttpStatusCode.NotFound;
        Assert.Contains("connexion", (await Assert.ThrowsAsync<WidgetGalleryException>(() => gallery.LoadAsync())).Message);
        server.Status = null; // hors ligne
        await Assert.ThrowsAsync<WidgetGalleryException>(() => gallery.DownloadAsync(widget, Downloads));
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public void Http_WithoutEncryption_IsRefused() => Assert.Throws<ArgumentException>(() => new WidgetGallery("http://galerie.example/"));

    // ------------------------------------------------------------------ Installation

    [Fact]
    public void InstalledByHand_IsNotManagedByTheGallery()
    {
        // Même si son archive prétend le contraire.
        var folder = TestData.WriteWidget(_temp.Combine("main"), TestData.Manifest(), (WidgetPackage.GalleryMarker, "1.0.0"));
        using var staged = _installer.Stage(folder);
        Assert.False(_installer.Commit(staged).IsFromGallery);
    }

    [Fact]
    public async Task InstallingAWidget_LeavesTheOthersUntouched()
    {
        TestData.WriteWidget(_temp.Combine("integres", "horloge"), TestData.Manifest(m => m.Id = "test.horloge"));
        _catalog.Reload();
        var clock = _catalog.Find("test.horloge");

        Publish("auteur.radio", "1.0.0");
        using var gallery = new WidgetGallery(_gallery);
        var first = await Install(gallery);
        Assert.Same(clock, _catalog.Find("test.horloge")); // même objet : pas rechargé à l'écran

        var again = await Install(gallery); // réinstallé à l'identique : lui est rechargé
        Assert.NotSame(first, again);
        _installer.Uninstall("auteur.radio");
        Assert.Null(_catalog.Find("auteur.radio"));
        Assert.Same(clock, _catalog.Find("test.horloge"));
    }

    // ------------------------------------------------------------------ Galerie du dépôt

    /// <summary>Le script de publication et Haayaa s'accordent : chaque widget du dossier gallery/ se télécharge et s'installe.</summary>
    [Fact]
    public async Task RepositoryGallery_IsPreparedByTheScript_AndInstalls()
    {
        var script = Path.Combine(TestData.RepoRoot, "build", "gallery.ps1");
        var start = new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-OutputDir", _gallery },
            RedirectStandardError = true,
        };
        start.Environment.Remove("PSModulePath"); // tests lancés depuis PowerShell 7 : ses modules ne vont pas à Windows PowerShell
        using var process = Process.Start(start)!;
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, errors);

        var sources = Directory.GetDirectories(Path.Combine(TestData.RepoRoot, "gallery"));
        var builtIn = Directory.GetDirectories(Path.Combine(TestData.RepoRoot, "widgets")).Select(d => WidgetPackage.Load(d, isBuiltIn: true).Id);
        using var gallery = new WidgetGallery(_gallery);
        var widgets = await gallery.LoadAsync();
        Assert.Equal(sources.Length, widgets.Count);
        Assert.Empty(widgets.Select(w => w.Id).Intersect(builtIn));
        foreach (var widget in widgets)
        {
            using var staged = _installer.Stage(await gallery.DownloadAsync(widget, Downloads));
            var installed = _installer.Commit(staged, fromGallery: true);
            Assert.Equal((widget.Id, widget.Manifest.Version), (installed.Id, installed.Manifest.Version));
            Assert.Empty(installed.Warnings);
        }
    }

    /// <summary>Serveur HTTPS simulé à partir d'un dossier.</summary>
    private sealed class FolderHandler(string folder) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        /// <summary>Réponse imposée ; null : serveur injoignable.</summary>
        public HttpStatusCode? Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(Status ?? throw new HttpRequestException("hors ligne"))
            {
                Content = new ByteArrayContent(Status == HttpStatusCode.OK ? File.ReadAllBytes(Path.Combine(folder, request.RequestUri.Segments[^1])) : Array.Empty<byte>()),
            });
        }
    }
}
