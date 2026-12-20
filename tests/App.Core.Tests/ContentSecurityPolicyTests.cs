using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public class ContentSecurityPolicyTests
{
    private static Dictionary<string, string[]> Parse(string csp) =>
        csp.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(p => p[0], p => p.Skip(1).ToArray());

    [Fact]
    public void WithoutNetwork_OnlyOwnOriginAndAppOrigin()
    {
        var csp = Parse(ContentSecurityPolicy.Build(TestData.Manifest(), networkGranted: false));
        Assert.Equal(new[] { "'self'", AppInfo.AppOrigin }, csp["connect-src"]);
        Assert.DoesNotContain(csp.Values.SelectMany(v => v), t => t is "https:" or "wss:" or "*" or "http:");
    }

    [Fact]
    public void WithNetworkAndNoHosts_AllowsHttpsAndWssOnly()
    {
        var csp = Parse(ContentSecurityPolicy.Build(TestData.Manifest(), networkGranted: true));
        Assert.Contains("https:", csp["connect-src"]);
        Assert.Contains("wss:", csp["connect-src"]);
        Assert.DoesNotContain("http:", csp["connect-src"]);
        Assert.DoesNotContain("ws:", csp["connect-src"]);
    }

    [Fact]
    public void WithNetworkAndHosts_AllowsOnlyListedHosts()
    {
        var m = TestData.Manifest(x =>
        {
            x.Permissions = new List<string> { WidgetPermissions.Network };
            x.NetworkHosts = new List<string> { "api.open-meteo.com" };
        });
        var csp = Parse(ContentSecurityPolicy.Build(m, networkGranted: true));
        Assert.Contains("https://api.open-meteo.com", csp["connect-src"]);
        Assert.Contains("wss://api.open-meteo.com", csp["connect-src"]);
        Assert.DoesNotContain("https:", csp["connect-src"]);
    }

    [Fact]
    public void HostsAreIgnoredWhenNetworkNotGranted()
    {
        var m = TestData.Manifest(x =>
        {
            x.Permissions = new List<string> { WidgetPermissions.Network };
            x.NetworkHosts = new List<string> { "api.open-meteo.com" };
        });
        var csp = ContentSecurityPolicy.Build(m, networkGranted: false);
        Assert.DoesNotContain("open-meteo", csp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AlwaysBlocksPluginsFormsAndBaseHijacking(bool network)
    {
        var csp = Parse(ContentSecurityPolicy.Build(TestData.Manifest(), network));
        Assert.Equal(new[] { "'none'" }, csp["object-src"]);
        Assert.Equal(new[] { "'none'" }, csp["form-action"]);
        Assert.Equal(new[] { "'self'" }, csp["base-uri"]);
        Assert.Equal(new[] { "'self'" }, csp["frame-src"]);
        Assert.DoesNotContain("'unsafe-eval'", csp["script-src"]);
    }
}
