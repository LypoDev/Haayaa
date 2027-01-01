using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public class ManifestValidatorTests
{
    [Fact]
    public void ValidManifest_HasNoErrors()
    {
        var r = ManifestValidator.Validate(TestData.Manifest());
        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
    }

    [Fact]
    public void NullManifest_IsInvalid()
    {
        Assert.False(ManifestValidator.Validate(null).IsValid);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("exemple.compteur")]
    [InlineData("a-b_c.d9")]
    public void ValidIds_AreAccepted(string id)
    {
        Assert.True(ManifestValidator.Validate(TestData.Manifest(m => m.Id = id)).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("-abc")]
    [InlineData("abc-")]
    [InlineData("Abc.def")]
    [InlineData("abc def")]
    [InlineData("../evil")]
    public void InvalidIds_AreRejected(string id)
    {
        Assert.False(ManifestValidator.Validate(TestData.Manifest(m => m.Id = id)).IsValid);
    }

    [Fact]
    public void IdLongerThan64_IsRejected()
    {
        Assert.False(ManifestValidator.Validate(TestData.Manifest(m => m.Id = new string('a', 65))).IsValid);
        Assert.True(ManifestValidator.Validate(TestData.Manifest(m => m.Id = new string('a', 64))).IsValid);
    }

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("2.3.4-beta.1", true)]
    [InlineData("1", false)]
    [InlineData("v1.0", false)]
    [InlineData("1.0.0.0.0", false)]
    public void Version_Format(string version, bool valid)
    {
        Assert.Equal(valid, ManifestValidator.Validate(TestData.Manifest(m => m.Version = version)).IsValid);
    }

    [Theory]
    [InlineData("../index.html")]
    [InlineData("/index.html")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("pages/../../x.html")]
    public void Entry_MustBeRelativeInsidePackage(string entry)
    {
        Assert.False(ManifestValidator.Validate(TestData.Manifest(m => m.Entry = entry)).IsValid);
    }

    [Fact]
    public void Entry_DefaultsToIndexHtml_AndMustExistWhenRootGiven()
    {
        using var dir = new TempDir();
        var m = TestData.Manifest(x => x.Entry = "  ");
        var r = ManifestValidator.Validate(m, dir.Path);
        Assert.Equal("index.html", m.Entry);
        Assert.False(r.IsValid); // index.html absent du dossier

        File.WriteAllText(dir.Combine("index.html"), "<p>ok</p>");
        Assert.True(ManifestValidator.Validate(TestData.Manifest(), dir.Path).IsValid);
    }

    [Theory]
    [InlineData(39, 200)]
    [InlineData(300, 4001)]
    [InlineData(double.NaN, 200)]
    public void DefaultSize_OutOfBounds_IsRejected(double w, double h)
    {
        Assert.False(ManifestValidator.Validate(TestData.Manifest(m => m.DefaultSize = new WidgetSize(w, h))).IsValid);
    }

    [Fact]
    public void MinSizeGreaterThanMaxSize_IsRejected()
    {
        var m = TestData.Manifest(x =>
        {
            x.MinSize = new WidgetSize(400, 300);
            x.MaxSize = new WidgetSize(200, 200);
        });
        Assert.False(ManifestValidator.Validate(m).IsValid);
    }

    [Fact]
    public void DefaultSizeOutsideMinMax_IsRejected()
    {
        var m = TestData.Manifest(x =>
        {
            x.DefaultSize = new WidgetSize(100, 100);
            x.MinSize = new WidgetSize(150, 150);
        });
        Assert.False(ManifestValidator.Validate(m).IsValid);
    }

    [Fact]
    public void EffectiveSizes_HaveSensibleDefaults()
    {
        var small = TestData.Manifest(x => x.DefaultSize = new WidgetSize(90, 60));
        Assert.Equal(90, small.EffectiveMinSize.Width);
        Assert.Equal(60, small.EffectiveMinSize.Height);
        Assert.Equal(1600, small.EffectiveMaxSize.Width);

        var big = TestData.Manifest(x => x.DefaultSize = new WidgetSize(2000, 1300));
        Assert.Equal(2000, big.EffectiveMaxSize.Width);
        Assert.Equal(1300, big.EffectiveMaxSize.Height);
        Assert.True(ManifestValidator.Validate(big).IsValid);
    }

    [Fact]
    public void Permissions_UnknownRemovedWithWarning_AndDuplicatesRemoved()
    {
        var m = TestData.Manifest(x => x.Permissions = new List<string> { "storage", "filesystem", " storage ", "system.read" });
        var r = ManifestValidator.Validate(m);
        Assert.True(r.IsValid);
        Assert.Equal(new[] { "storage", "system.read" }, m.Permissions);
        Assert.Contains(r.Warnings, w => w.Contains("filesystem"));
    }

    [Fact]
    public void NetworkHosts_IgnoredWithoutNetworkPermission()
    {
        var m = TestData.Manifest(x => x.NetworkHosts = new List<string> { "api.example.com" });
        var r = ManifestValidator.Validate(m);
        Assert.True(r.IsValid);
        Assert.Null(m.NetworkHosts);
        Assert.NotEmpty(r.Warnings);
    }

    [Fact]
    public void NetworkHosts_AreNormalized()
    {
        var m = TestData.Manifest(x =>
        {
            x.Permissions = new List<string> { WidgetPermissions.Network };
            x.NetworkHosts = new List<string> { " API.Example.com ", "*.open-meteo.com", "example.org:8443" };
        });
        var r = ManifestValidator.Validate(m);
        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Equal(new[] { "api.example.com", "*.open-meteo.com", "example.org:8443" }, m.NetworkHosts);
    }

    [Theory]
    [InlineData("https://api.example.com")]
    [InlineData("api.example.com/path")]
    [InlineData("*")]
    [InlineData("exa mple.com")]
    [InlineData("api.example.com; script-src *")]
    public void NetworkHosts_InvalidEntries_AreRejected(string host)
    {
        var m = TestData.Manifest(x =>
        {
            x.Permissions = new List<string> { WidgetPermissions.Network };
            x.NetworkHosts = new List<string> { host };
        });
        Assert.False(ManifestValidator.Validate(m).IsValid);
    }

    [Fact]
    public void MinAppVersion_NewerThanApp_IsRejected()
    {
        Assert.False(ManifestValidator.Validate(TestData.Manifest(m => m.MinAppVersion = "999.0")).IsValid);
        Assert.True(ManifestValidator.Validate(TestData.Manifest(m => m.MinAppVersion = "0.1")).IsValid);
    }

    [Fact]
    public void IconWithParentPath_IsDroppedWithWarning()
    {
        var m = TestData.Manifest(x => x.Icon = "../secret.png");
        var r = ManifestValidator.Validate(m);
        Assert.True(r.IsValid);
        Assert.Null(m.Icon);
        Assert.NotEmpty(r.Warnings);
    }

    public static IEnumerable<object[]> ShippedWidgetFolders()
    {
        foreach (var dir in new[] { "widgets", "gallery" }.SelectMany(d => Directory.EnumerateDirectories(Path.Combine(TestData.RepoRoot, d))))
        {
            yield return new object[] { Path.GetRelativePath(TestData.RepoRoot, dir) };
        }

        yield return new object[] { Path.Combine("docs", "examples", "compteur") };
    }

    [Theory]
    [MemberData(nameof(ShippedWidgetFolders))]
    public void ShippedWidgets_LoadWithoutErrorsOrWarnings(string folder)
    {
        var package = WidgetPackage.Load(Path.Combine(TestData.RepoRoot, folder), isBuiltIn: true);
        Assert.Empty(package.Warnings);
        Assert.NotNull(package.ResolveFile("/"));
    }

    [Fact]
    public void BuiltInWidgets_AreTheEightExpected()
    {
        var ids = Directory.EnumerateDirectories(Path.Combine(TestData.RepoRoot, "widgets"))
            .Select(d => WidgetPackage.Load(d, isBuiltIn: true).Id)
            .OrderBy(x => x)
            .ToArray();
        Assert.Equal(new[]
        {
            "haayaa.calendar", "haayaa.clock", "haayaa.media", "haayaa.notes",
            "haayaa.system-monitor", "haayaa.timer", "haayaa.todo", "haayaa.weather",
        }, ids);
    }
}
