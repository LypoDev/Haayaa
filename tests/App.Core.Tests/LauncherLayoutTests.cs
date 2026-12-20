using Haayaa.Core.Launcher;

namespace Haayaa.Core.Tests;

public class LauncherLayoutTests
{
    [Fact]
    public void Pin_AddsOnce_IgnoringCase()
    {
        var l = new LauncherLayout();
        Assert.True(l.Pin("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
        Assert.False(l.Pin("microsoft.windowscalculator_8wekyb3d8bbwe!app"));
        Assert.False(l.Pin("  "));
        Assert.Single(l.Pinned);
    }

    [Fact]
    public void Pin_AtIndex_AndUnpin()
    {
        var l = new LauncherLayout();
        l.Pin("a");
        l.Pin("c");
        l.Pin("b", index: 1);
        l.Pin("z", index: 99);
        Assert.Equal(new[] { "a", "b", "c", "z" }, l.Pinned);

        Assert.True(l.Unpin("B"));
        Assert.False(l.Unpin("b"));
        Assert.Equal(new[] { "a", "c", "z" }, l.Pinned);
    }

    [Fact]
    public void MovePinned_Reorders_AndClamps()
    {
        var l = new LauncherLayout { Pinned = { "a", "b", "c", "d" } };
        Assert.True(l.MovePinned("d", 0));
        Assert.Equal(new[] { "d", "a", "b", "c" }, l.Pinned);
        Assert.True(l.MovePinned("d", 42));
        Assert.Equal(new[] { "a", "b", "c", "d" }, l.Pinned);
        Assert.False(l.MovePinned("d", 3));
        Assert.False(l.MovePinned("inconnue", 0));
    }

    [Fact]
    public void AddGroup_CleansName_AndDeduplicatesApps()
    {
        var l = new LauncherLayout();
        var g = l.AddGroup("   Jeux    vidéo  ", new[] { "steam", "STEAM", "", "battle" });
        Assert.Equal("Jeux vidéo", g.Name);
        Assert.Equal(new[] { "steam", "battle" }, g.Apps);
        Assert.False(string.IsNullOrEmpty(g.Id));

        var unnamed = l.AddGroup("  ");
        Assert.Equal(LauncherLayout.DefaultGroupName, unnamed.Name);
        Assert.NotEqual(g.Id, unnamed.Id);

        var tooLong = l.AddGroup(new string('x', 100));
        Assert.Equal(LauncherLayout.MaxNameLength, tooLong.Name.Length);
    }

    [Fact]
    public void RenameGroup_RefusesEmptyName()
    {
        var l = new LauncherLayout();
        var g = l.AddGroup("Travail");
        Assert.False(l.RenameGroup(g.Id, "   "));
        Assert.Equal("Travail", g.Name);
        Assert.True(l.RenameGroup(g.Id, " Bureau "));
        Assert.Equal("Bureau", g.Name);
        Assert.False(l.RenameGroup("inconnu", "Nom"));
    }

    [Fact]
    public void GroupApps_AddMoveRemove()
    {
        var l = new LauncherLayout();
        var g = l.AddGroup("Outils");
        Assert.True(l.AddToGroup(g.Id, "calc"));
        Assert.True(l.AddToGroup(g.Id, "notepad"));
        Assert.False(l.AddToGroup(g.Id, "CALC"));
        Assert.True(l.AddToGroup(g.Id, "paint", index: 0));
        Assert.Equal(new[] { "paint", "calc", "notepad" }, g.Apps);

        Assert.True(l.MoveInGroup(g.Id, "paint", 2));
        Assert.Equal(new[] { "calc", "notepad", "paint" }, g.Apps);

        Assert.True(l.RemoveFromGroup(g.Id, "Notepad"));
        Assert.False(l.RemoveFromGroup(g.Id, "notepad"));
        Assert.Equal(new[] { "calc", "paint" }, g.Apps);
        Assert.False(l.AddToGroup("inconnu", "calc"));
    }

    [Fact]
    public void MoveGroup_AndRemoveGroup()
    {
        var l = new LauncherLayout();
        var a = l.AddGroup("A");
        var b = l.AddGroup("B");
        var c = l.AddGroup("C");
        Assert.True(l.MoveGroup(c.Id, 0));
        Assert.Equal(new[] { "C", "A", "B" }, l.Groups.Select(g => g.Name));
        Assert.True(l.RemoveGroup(a.Id));
        Assert.False(l.RemoveGroup(a.Id));
        Assert.Equal(new[] { c.Id, b.Id }, l.Groups.Select(g => g.Id));
    }

    [Fact]
    public void MoveApp_WithinSection_UsesDisplayedIndex()
    {
        var l = new LauncherLayout { Pinned = { "a", "b", "c", "d" } };

        // « a » déposé entre « c » et « d » (position affichée 3).
        Assert.True(l.MoveApp("a", null, null, 3));
        Assert.Equal(new[] { "b", "c", "a", "d" }, l.Pinned);

        // « d » déposé en tête.
        Assert.True(l.MoveApp("d", null, null, 0));
        Assert.Equal(new[] { "d", "b", "c", "a" }, l.Pinned);

        // Déposé à sa propre place : rien ne change.
        Assert.False(l.MoveApp("b", null, null, 1));
        Assert.False(l.MoveApp("b", null, null, 2));
    }

    [Fact]
    public void MoveApp_BetweenSections()
    {
        var l = new LauncherLayout { Pinned = { "a", "b" } };
        var g = l.AddGroup("Outils", new[] { "x", "y" });

        Assert.True(l.MoveApp("a", null, g.Id, 1));
        Assert.Equal(new[] { "b" }, l.Pinned);
        Assert.Equal(new[] { "x", "a", "y" }, g.Apps);

        Assert.True(l.MoveApp("y", g.Id, null, 0));
        Assert.Equal(new[] { "y", "b" }, l.Pinned);
        Assert.Equal(new[] { "x", "a" }, g.Apps);

        Assert.False(l.MoveApp("x", g.Id, "inconnu", 0));
        Assert.Equal(new[] { "x", "a" }, g.Apps);
    }

    [Fact]
    public void RemoveEverywhere_ClearsPinsAndGroups()
    {
        var l = new LauncherLayout { Pinned = { "calc", "edge" } };
        var g1 = l.AddGroup("Un", new[] { "calc", "paint" });
        var g2 = l.AddGroup("Deux", new[] { "CALC" });
        Assert.Equal(3, l.RemoveEverywhere("calc"));
        Assert.Equal(new[] { "edge" }, l.Pinned);
        Assert.Equal(new[] { "paint" }, g1.Apps);
        Assert.Empty(g2.Apps);
    }

    [Fact]
    public void Normalize_FixesHandEditedFile()
    {
        var l = new LauncherLayout
        {
            Version = 0,
            Pinned = { "a", " a ", "", "b" },
            Groups =
            {
                new LauncherGroup { Id = "x", Name = "  ", Apps = { "c", "C", " " } },
                new LauncherGroup { Id = "x", Name = "Deux" },
                new LauncherGroup { Id = "", Name = "Trois" },
            },
        };
        l.Normalize();
        Assert.Equal(LauncherLayout.CurrentVersion, l.Version);
        Assert.Equal(new[] { "a", "b" }, l.Pinned);
        Assert.Equal(LauncherLayout.DefaultGroupName, l.Groups[0].Name);
        Assert.Equal(new[] { "c" }, l.Groups[0].Apps);
        Assert.Equal(3, l.Groups.Select(g => g.Id).Distinct().Count());
        Assert.All(l.Groups, g => Assert.False(string.IsNullOrWhiteSpace(g.Id)));
    }
}

public class LauncherStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string PathOf => _dir.Combine("launcher.json");

    [Fact]
    public void MissingFile_IsNew_AndEmpty()
    {
        using var store = LauncherStore.Load(PathOf);
        Assert.True(store.IsNew);
        Assert.Empty(store.Current.Pinned);
        Assert.Empty(store.Current.Groups);
        Assert.False(File.Exists(PathOf));
    }

    [Fact]
    public void Update_NotifiesAndPersists()
    {
        string? groupId = null;
        using (var store = LauncherStore.Load(PathOf))
        {
            var notified = 0;
            store.Changed += _ => notified++;
            store.Update(l =>
            {
                l.Pin("Microsoft.Windows.Explorer");
                groupId = l.AddGroup("Jeux", new[] { "steam" }).Id;
            });
            Assert.Equal(1, notified);
            Assert.False(store.IsNew);
        }

        using var reloaded = LauncherStore.Load(PathOf);
        Assert.False(reloaded.IsNew);
        Assert.Equal(new[] { "Microsoft.Windows.Explorer" }, reloaded.Current.Pinned);
        var group = Assert.Single(reloaded.Current.Groups);
        Assert.Equal(groupId, group.Id);
        Assert.Equal("Jeux", group.Name);
        Assert.Equal(new[] { "steam" }, group.Apps);
    }

    [Fact]
    public void CorruptedFile_IsBackedUp_AndTreatedAsNew()
    {
        File.WriteAllText(PathOf, "{ pas du json");
        using var store = LauncherStore.Load(PathOf);
        Assert.True(store.IsNew);
        Assert.Empty(store.Current.Pinned);
        Assert.Single(Directory.GetFiles(_dir.Path, "launcher.json.corrupt-*"));
    }
}

public class AppNamesTests
{
    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Calculatrice", null, true)]
    [InlineData(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Steam\steam.exe", "Steam", @"C:\Program Files\Steam\steam.exe", true)]
    [InlineData(@"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\App\uninstall.exe", "Désinstaller App", null, false)]
    [InlineData(@"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\App\unins000.exe", "App", null, false)]
    [InlineData("https://www.example.com/", "Site web", null, false)]
    [InlineData(@"C:\Apps\readme.txt", "Lisez-moi", null, false)]
    [InlineData("App.Help", "Aide", @"C:\Apps\help.chm", false)]
    [InlineData("App.Uninstaller", "Uninstall Tool", null, false)]
    [InlineData("", "Sans identifiant", null, false)]
    [InlineData("id", "  ", null, false)]
    public void IsApplication_FiltersNoise(string id, string name, string? target, bool expected) =>
        Assert.Equal(expected, AppNames.IsApplication(id, name, target));

    [Theory]
    [InlineData("Éditeur de texte", "E")]
    [InlineData("  zoom", "Z")]
    [InlineData("7-Zip", "#")]
    [InlineData("Œuvre", "O")]
    [InlineData("", "#")]
    [InlineData(null, "#")]
    public void IndexLetter_IgnoresAccents(string? name, string expected) =>
        Assert.Equal(expected, AppNames.IndexLetter(name));

    [Fact]
    public void MatchScore_IsCaseAndAccentInsensitive()
    {
        Assert.True(AppNames.MatchScore("Paramètres", "parametres") > 0);
        Assert.True(AppNames.MatchScore("Visual Studio Code", "code") > 0);
        Assert.True(AppNames.MatchScore("Visual Studio Code", "vis cod") > 0);
        Assert.Equal(-1, AppNames.MatchScore("Paint", "xyz"));
        Assert.Equal(-1, AppNames.MatchScore("Visual Studio Code", "code python"));
        Assert.Equal(0, AppNames.MatchScore("Paint", "   "));
    }

    [Fact]
    public void MatchScore_PrefersNameStart_ThenWordStart_ThenShortNames()
    {
        var start = AppNames.MatchScore("Calculatrice", "calc");
        var word = AppNames.MatchScore("Outil calcul", "calc");
        var inside = AppNames.MatchScore("Mescalcul", "calc");
        Assert.True(start > word);
        Assert.True(word > inside);
        Assert.True(AppNames.MatchScore("Paint", "paint") > AppNames.MatchScore("Paint 3D", "paint"));
    }
}
