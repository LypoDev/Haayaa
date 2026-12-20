using Haayaa.Core.Permissions;
using Haayaa.Core.Settings;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

public class PermissionServiceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private readonly PermissionService _permissions;
    private readonly List<string> _changed = new();

    public PermissionServiceTests()
    {
        _settings = SettingsStore.Load(_dir.Combine("settings.json"));
        _permissions = new PermissionService(_settings);
        _permissions.Changed += id => _changed.Add(id);
    }

    public void Dispose()
    {
        _settings.Dispose();
        _dir.Dispose();
    }

    private WidgetPackage Package(bool builtIn, params string[] permissions) =>
        WidgetPackage.Load(TestData.WriteWidget(_dir.Combine(Guid.NewGuid().ToString("N")),
            TestData.Manifest(m => m.Permissions = permissions.ToList())), builtIn);

    [Fact]
    public void NoDecision_MeansNotGranted()
    {
        Assert.Null(_permissions.GetDecision("test.widget", WidgetPermissions.SystemRead));
        Assert.False(_permissions.IsGranted("test.widget", WidgetPermissions.SystemRead));
        Assert.False(_permissions.HasDecisions("test.widget"));
    }

    [Fact]
    public void SetDecisions_StoresEachChoice_AndDropsUnknownPermissions()
    {
        _permissions.SetDecisions("test.widget", new Dictionary<string, bool>
        {
            [WidgetPermissions.Storage] = true,
            [WidgetPermissions.SystemRead] = false,
            ["filesystem"] = true,
        });

        Assert.True(_permissions.IsGranted("test.widget", WidgetPermissions.Storage));
        Assert.False(_permissions.IsGranted("test.widget", WidgetPermissions.SystemRead));
        Assert.Equal(false, _permissions.GetDecision("test.widget", WidgetPermissions.SystemRead));
        Assert.Null(_permissions.GetDecision("test.widget", "filesystem"));
        Assert.Equal(new[] { "test.widget" }, _changed);
    }

    [Fact]
    public void SameDecisionsTwice_RaisesChangedOnce()
    {
        var d = new Dictionary<string, bool> { [WidgetPermissions.Network] = true };
        _permissions.SetDecisions("test.widget", d);
        _permissions.SetDecisions("test.widget", d);
        _permissions.Set("test.widget", WidgetPermissions.Network, true);
        Assert.Single(_changed);

        _permissions.Set("test.widget", WidgetPermissions.Network, false);
        Assert.Equal(2, _changed.Count);
        Assert.False(_permissions.IsGranted("test.widget", WidgetPermissions.Network));
    }

    [Fact]
    public void Forget_RemovesAllDecisions()
    {
        _permissions.Set("test.widget", WidgetPermissions.Storage, true);
        _permissions.Forget("test.widget");
        Assert.False(_permissions.HasDecisions("test.widget"));
        Assert.False(_permissions.IsGranted("test.widget", WidgetPermissions.Storage));
    }

    [Fact]
    public void BuiltInDefaults_GrantOnlyBuiltInPackages_AndKeepUserRefusals()
    {
        var thirdParty = Package(builtIn: false, WidgetPermissions.SystemRead);
        Assert.False(_permissions.EnsureBuiltInDefaults(thirdParty));
        Assert.False(_permissions.IsGranted(thirdParty.Id, WidgetPermissions.SystemRead));

        var builtIn = Package(builtIn: true, WidgetPermissions.SystemRead, WidgetPermissions.Storage);
        _permissions.Set(builtIn.Id, WidgetPermissions.Storage, false); // refus explicite de l'utilisateur
        Assert.True(_permissions.EnsureBuiltInDefaults(builtIn));
        Assert.True(_permissions.IsGranted(builtIn.Id, WidgetPermissions.SystemRead));
        Assert.False(_permissions.IsGranted(builtIn.Id, WidgetPermissions.Storage));
        Assert.False(_permissions.EnsureBuiltInDefaults(builtIn)); // rien de nouveau
    }

    [Fact]
    public void Describe_ListsRequestedPermissionsWithState()
    {
        var m = TestData.Manifest(x => x.Permissions = new List<string> { WidgetPermissions.Storage, WidgetPermissions.Media });
        _permissions.Set(m.Id, WidgetPermissions.Media, true);
        var described = _permissions.Describe(m);
        Assert.Equal(2, described.Count);
        Assert.False(described.Single(d => d.Info.Id == WidgetPermissions.Storage).Granted);
        Assert.True(described.Single(d => d.Info.Id == WidgetPermissions.Media).Granted);
        Assert.All(described, d => Assert.False(string.IsNullOrWhiteSpace(d.Info.Title)));
    }

    [Fact]
    public void Decisions_ArePersisted()
    {
        _permissions.Set("test.widget", WidgetPermissions.ThemeRead, true);
        _settings.SaveNow();
        using var reloaded = SettingsStore.Load(_dir.Combine("settings.json"));
        Assert.True(new PermissionService(reloaded).IsGranted("test.widget", WidgetPermissions.ThemeRead));
    }
}
