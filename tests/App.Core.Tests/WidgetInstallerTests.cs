using System.IO.Compression;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public class WidgetInstallerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly WidgetCatalog _catalog;
    private readonly WidgetInstaller _installer;

    public WidgetInstallerTests()
    {
        Directory.CreateDirectory(_dir.Combine("builtin"));
        TestData.WriteWidget(_dir.Combine("builtin", "clock"), TestData.Manifest(m => m.Id = "haayaa.clock"));
        _catalog = new WidgetCatalog(_dir.Combine("builtin"), _dir.Combine("user"));
        _catalog.Reload();
        _installer = new WidgetInstaller(_catalog, _dir.Combine("user"), _dir.Combine("tmp"));
    }

    public void Dispose() => _dir.Dispose();

    private string Source(string id = "test.widget") =>
        TestData.WriteWidget(_dir.Combine("src", id), TestData.Manifest(m => m.Id = id), ("app.js", "console.log(1)"));

    [Fact]
    public void InstallFromFolder_CopiesAndRegisters()
    {
        using var staged = _installer.Stage(Source());
        Assert.Null(staged.Existing);
        var installed = _installer.Commit(staged);

        Assert.False(installed.IsBuiltIn);
        Assert.True(File.Exists(_dir.Combine("user", "test.widget", "app.js")));
        Assert.NotNull(_catalog.Find("test.widget"));
        Assert.False(Directory.Exists(staged.StagingRoot));
    }

    [Fact]
    public void InstallFromManifestPath_Works()
    {
        var src = Source();
        using var staged = _installer.Stage(Path.Combine(src, "manifest.json"));
        Assert.Equal("test.widget", staged.Package.Id);
    }

    [Fact]
    public void InstallFromZip_WithTopLevelFolder()
    {
        var zip = _dir.Combine("w.zip");
        ZipFile.CreateFromDirectory(Source(), zip, CompressionLevel.Fastest, includeBaseDirectory: true);
        using var staged = _installer.Stage(zip);
        _installer.Commit(staged);
        Assert.True(File.Exists(_dir.Combine("user", "test.widget", "index.html")));
    }

    [Theory]
    [InlineData("dossier")]
    [InlineData("manifeste")]
    [InlineData("archive")]
    public void GuideExample_InstallsFromFolderManifestOrZip(string form)
    {
        // Exemple du guide (docs/examples/compteur), tel que l'utilisateur l'installe : dossier, manifest.json, ou
        // archive publiée avec chaque version (widget-exemple-compteur.zip, dossier « compteur » à la racine).
        var folder = Path.Combine(TestData.RepoRoot, "docs", "examples", "compteur");
        var source = form switch
        {
            "dossier" => folder,
            "manifeste" => Path.Combine(folder, "manifest.json"),
            _ => _dir.Combine("widget-exemple-compteur.zip"),
        };
        if (form == "archive")
        {
            ZipFile.CreateFromDirectory(folder, source, CompressionLevel.Optimal, includeBaseDirectory: true);
        }

        using var staged = _installer.Stage(source);
        Assert.Equal("exemple.compteur", staged.Package.Id);
        Assert.Equal(new[] { "storage", "system.read" }, staged.Package.Manifest.Permissions);
        Assert.Empty(staged.Package.Warnings);
        var installed = _installer.Commit(staged);
        Assert.False(installed.IsBuiltIn);
        Assert.True(File.Exists(_dir.Combine("user", "exemple.compteur", "compteur.js")));
        Assert.NotNull(_catalog.Find("exemple.compteur"));
    }

    [Fact]
    public void InstallFromZip_WithFilesAtRoot()
    {
        var zip = _dir.Combine("w.zip");
        ZipFile.CreateFromDirectory(Source(), zip, CompressionLevel.Fastest, includeBaseDirectory: false);
        using var staged = _installer.Stage(zip);
        Assert.Equal("test.widget", staged.Package.Id);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("w/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    public void ZipSlip_IsRefused(string entryName)
    {
        var zip = _dir.Combine("evil.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            {
                w.Write("{}");
            }

            using (var w = new StreamWriter(archive.CreateEntry(entryName).Open()))
            {
                w.Write("pwned");
            }
        }

        Assert.Throws<WidgetPackageException>(() => _installer.Stage(zip));
        Assert.False(File.Exists(_dir.Combine("tmp", "evil.txt")));
        Assert.False(File.Exists(_dir.Combine("evil.txt")));
        Assert.Empty(Directory.EnumerateDirectories(_dir.Combine("tmp", "staging")));
    }

    [Fact]
    public void ZipWithTooManyEntries_IsRefused()
    {
        var zip = _dir.Combine("big.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            for (var i = 0; i <= WidgetInstaller.MaxEntries; i++)
            {
                archive.CreateEntry($"f{i}.txt");
            }
        }

        Assert.Throws<WidgetPackageException>(() => _installer.Stage(zip));
    }

    [Fact]
    public void BuiltInIdentifier_CannotBeReplaced()
    {
        var ex = Assert.Throws<WidgetPackageException>(() => _installer.Stage(Source("haayaa.clock")));
        Assert.Contains("réservé", ex.Message);
    }

    [Fact]
    public void UserFolderWithBuiltInId_IsIgnoredByCatalog()
    {
        TestData.WriteWidget(_dir.Combine("user", "fake"), TestData.Manifest(m => m.Id = "haayaa.clock"));
        _catalog.Reload();
        Assert.True(_catalog.Find("haayaa.clock")!.IsBuiltIn);
        Assert.Single(_catalog.LoadErrors);
    }

    [Fact]
    public void Reinstall_ReplacesPreviousVersion()
    {
        using (var first = _installer.Stage(Source()))
        {
            _installer.Commit(first);
        }

        var v2 = TestData.WriteWidget(_dir.Combine("src2"), TestData.Manifest(m => m.Version = "2.0.0"));
        using var second = _installer.Stage(v2);
        Assert.NotNull(second.Existing);
        var installed = _installer.Commit(second);

        Assert.Equal("2.0.0", installed.Manifest.Version);
        Assert.False(File.Exists(_dir.Combine("user", "test.widget", "app.js"))); // fichiers de l'ancienne version retirés
        Assert.Single(Directory.EnumerateDirectories(_dir.Combine("user")));
    }

    [Fact]
    public void Uninstall_RemovesUserWidget_ButNotBuiltIn()
    {
        using (var staged = _installer.Stage(Source()))
        {
            _installer.Commit(staged);
        }

        _installer.Uninstall("test.widget");
        Assert.Null(_catalog.Find("test.widget"));
        Assert.False(Directory.Exists(_dir.Combine("user", "test.widget")));

        Assert.Throws<WidgetPackageException>(() => _installer.Uninstall("haayaa.clock"));
        Assert.True(Directory.Exists(_dir.Combine("builtin", "clock")));
    }

    [Fact]
    public void InvalidSource_IsRefused()
    {
        var txt = _dir.Combine("notes.txt");
        File.WriteAllText(txt, "x");
        Assert.Throws<WidgetPackageException>(() => _installer.Stage(txt));
        Assert.Throws<WidgetPackageException>(() => _installer.Stage(_dir.Combine("inexistant")));
    }
}
