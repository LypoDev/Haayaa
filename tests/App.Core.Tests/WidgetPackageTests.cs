using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public class WidgetPackageTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly WidgetPackage _package;

    public WidgetPackageTests()
    {
        File.WriteAllText(_dir.Combine("secret.txt"), "hors du widget");
        var folder = TestData.WriteWidget(_dir.Combine("w"), TestData.Manifest(),
            ("css/style.css", "body{}"), ("images/mon image.svg", "<svg/>"));
        _package = WidgetPackage.Load(folder, isBuiltIn: false);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Root_ResolvesToEntry()
    {
        Assert.Equal(Path.Combine(_package.RootPath, "index.html"), _package.ResolveFile("/"));
        Assert.Equal(Path.Combine(_package.RootPath, "index.html"), _package.ResolveFile(""));
    }

    [Theory]
    [InlineData("/css/style.css")]
    [InlineData("css/style.css")]
    [InlineData("/images/mon%20image.svg")]
    public void FilesInsidePackage_Resolve(string url)
    {
        Assert.NotNull(_package.ResolveFile(url));
    }

    [Theory]
    [InlineData("/../secret.txt")]
    [InlineData("/%2e%2e/secret.txt")]
    [InlineData("/css/../../secret.txt")]
    [InlineData("/..%5csecret.txt")]
    [InlineData("/C:/Windows/win.ini")]
    [InlineData("/%00index.html")]
    [InlineData("/missing.js")]
    public void PathsOutsidePackageOrMissing_AreRefused(string url)
    {
        Assert.Null(_package.ResolveFile(url));
    }

    [Fact]
    public void SiblingFolderWithSamePrefix_IsRefused()
    {
        // « w-evil » commence comme « w » : la comparaison doit se faire sur le dossier complet.
        Directory.CreateDirectory(_dir.Combine("w-evil"));
        File.WriteAllText(_dir.Combine("w-evil", "x.js"), "x");
        Assert.Null(_package.ResolveFile("/../w-evil/x.js"));
    }

    [Fact]
    public void Load_ThrowsOnMissingOrInvalidManifest()
    {
        Directory.CreateDirectory(_dir.Combine("vide"));
        Assert.Throws<WidgetPackageException>(() => WidgetPackage.Load(_dir.Combine("vide"), false));

        Directory.CreateDirectory(_dir.Combine("casse"));
        File.WriteAllText(_dir.Combine("casse", "manifest.json"), "{ pas du json");
        Assert.Throws<WidgetPackageException>(() => WidgetPackage.Load(_dir.Combine("casse"), false));

        TestData.WriteWidget(_dir.Combine("mauvais"), TestData.Manifest(m => m.Id = "X"));
        Assert.Throws<WidgetPackageException>(() => WidgetPackage.Load(_dir.Combine("mauvais"), false));
    }
}
