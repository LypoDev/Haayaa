using Haayaa.Core.Settings;

namespace Haayaa.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string PathOf => _dir.Combine("settings.json");

    [Fact]
    public void MissingFile_GivesDefaults()
    {
        using var store = SettingsStore.Load(PathOf);
        var s = store.Current;
        Assert.Equal(EditSettings.DefaultHotKey, s.Edit.HotKey);
        Assert.Equal("Win+Shift+E", s.Edit.HotKey);
        Assert.Equal(WidgetLayer.BehindIcons, s.General.Layer);
        Assert.False(s.General.StartWithWindows);
        Assert.True(s.Dock.Enabled);
        Assert.True(s.Dock.ReplaceTaskbar);
        Assert.True(s.Dock.UseLauncher);
        Assert.True(s.Dock.ShowSystemIcons);
        Assert.True(s.Dock.ShowTrayIcons);
        Assert.True(s.Appearance.Shadow);
        Assert.Equal(AppSettings.CurrentVersion, s.Version);
        Assert.Null(s.Dock.Pins);
        Assert.Empty(s.Permissions);
    }

    [Fact]
    public void OutOfRangeValues_AreClamped()
    {
        File.WriteAllText(PathOf, """
            {
              "appearance": { "cardOpacity": 5, "cornerRadius": -3 },
              "edit": { "gridSize": 1, "hotKey": "  " },
              "dock": { "iconSize": 500 },
              "general": null
            }
            """);
        using var store = SettingsStore.Load(PathOf);
        var s = store.Current;
        Assert.Equal(1.0, s.Appearance.CardOpacity);
        Assert.Equal(0, s.Appearance.CornerRadius);
        Assert.Equal(4, s.Edit.GridSize);
        Assert.Equal(EditSettings.DefaultHotKey, s.Edit.HotKey);
        Assert.Equal(96, s.Dock.IconSize);
        Assert.NotNull(s.General);
    }

    [Fact]
    public void CommentsAndTrailingCommas_AreAccepted()
    {
        File.WriteAllText(PathOf, """
            {
              // réglage modifié à la main
              "dock": { "enabled": true, "position": "left", },
            }
            """);
        using var store = SettingsStore.Load(PathOf);
        Assert.True(store.Current.Dock.Enabled);
        Assert.Equal(DockPosition.Left, store.Current.Dock.Position);
    }

    [Fact]
    public void CorruptedFile_IsBackedUp_AndDefaultsUsed()
    {
        File.WriteAllText(PathOf, "{ \"dock\": ");
        using var store = SettingsStore.Load(PathOf);
        Assert.Equal(new DockSettings().Enabled, store.Current.Dock.Enabled);
        Assert.Equal(AppSettings.CurrentVersion, store.Current.Version);
        Assert.Single(Directory.EnumerateFiles(_dir.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public void Update_NotifiesNormalizesAndPersists()
    {
        AppSettings? notified = null;
        using (var store = SettingsStore.Load(PathOf))
        {
            store.Changed += s => notified = s;
            store.Update(s =>
            {
                s.Appearance.Theme = ThemeMode.Light;
                s.Dock.Enabled = true;
                s.Dock.Position = DockPosition.Right;
                s.Dock.IconSize = 10; // corrigé à 24
                s.Dock.Pins = new List<DockPin> { new() { Path = @"C:\Windows\explorer.exe", Name = "Explorateur" } };
                s.Permissions["test.widget"] = new Dictionary<string, bool> { ["system.read"] = true };
            });
            Assert.Same(store.Current, notified);
            Assert.Equal(24, store.Current.Dock.IconSize);
        } // Dispose enregistre

        var json = File.ReadAllText(PathOf);
        Assert.Contains("\"theme\": \"light\"", json);   // énumérations en chaînes camelCase
        Assert.Contains("\"position\": \"right\"", json);
        Assert.Contains("\"system.read\": true", json);   // clés de dictionnaire inchangées

        using var reloaded = SettingsStore.Load(PathOf);
        Assert.Equal(ThemeMode.Light, reloaded.Current.Appearance.Theme);
        Assert.Equal(DockPosition.Right, reloaded.Current.Dock.Position);
        Assert.Equal("Explorateur", reloaded.Current.Dock.Pins!.Single().Name);
        Assert.True(reloaded.Current.Permissions["test.widget"]["system.read"]);
    }
}

public class SettingsMigrationTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string PathOf => _dir.Combine("settings.json");

    [Fact]
    public void Version1_TurnsOnDockAndTaskbarReplacement_Once()
    {
        File.WriteAllText(PathOf, """
            { "version": 1, "dock": { "enabled": false, "replaceTaskbar": false, "iconSize": 52 }, "appearance": { "blur": false } }
            """);
        using (var store = SettingsStore.Load(PathOf))
        {
            var s = store.Current;
            Assert.Equal(AppSettings.CurrentVersion, s.Version);
            Assert.True(s.Dock.Enabled);
            Assert.True(s.Dock.ReplaceTaskbar);
            Assert.Equal(52, s.Dock.IconSize);
            Assert.False(s.Appearance.Blur);

            // Le fichier est réécrit aussitôt (version actuelle).
            Assert.Contains($"\"version\": {AppSettings.CurrentVersion}", File.ReadAllText(PathOf));

            // L'utilisateur désactive ensuite le remplacement : ce choix doit être conservé.
            store.Update(x => x.Dock.ReplaceTaskbar = false);
            store.SaveNow();
        }

        using var reloaded = SettingsStore.Load(PathOf);
        Assert.True(reloaded.Current.Dock.Enabled);
        Assert.False(reloaded.Current.Dock.ReplaceTaskbar);
    }

    [Fact]
    public void NewOptions_AreOnForExistingSettings()
    {
        // Réglages écrits avant l'arrivée de la touche Windows : l'option est active, et un refus explicite est conservé.
        File.WriteAllText(PathOf, """{ "version": 2, "dock": { "useLauncher": true } }""");
        using (var store = SettingsStore.Load(PathOf))
        {
            Assert.True(store.Current.Dock.WinKeyOpensLauncher);
            Assert.True(store.Current.Dock.HideOnMaximized);
            Assert.True(store.Current.General.WidgetMemorySaver);
            Assert.True(store.Current.General.CheckForUpdates);
            store.Update(x => x.Dock.WinKeyOpensLauncher = false);
            store.SaveNow();
        }

        using var reloaded = SettingsStore.Load(PathOf);
        Assert.False(reloaded.Current.Dock.WinKeyOpensLauncher);
        Assert.True(reloaded.Current.Dock.UseLauncher);
    }

    [Theory]
    [InlineData("Ctrl+Alt+E")]
    [InlineData("ctrl + alt + e")]
    [InlineData("Alt+Ctrl+E")]
    public void Version2_OldDefaultHotKey_IsReplaced(string legacy)
    {
        // Ctrl+Alt+E, défaut de la version 0.1.0, empêchait de taper « € » (AltGr+E).
        File.WriteAllText(PathOf, $$"""{ "version": 2, "edit": { "hotKey": "{{legacy}}", "gridSize": 24 } }""");
        using (var store = SettingsStore.Load(PathOf))
        {
            Assert.Equal(EditSettings.DefaultHotKey, store.Current.Edit.HotKey);
            Assert.Equal(24, store.Current.Edit.GridSize);
            Assert.Equal(AppSettings.CurrentVersion, store.Current.Version);

            // Remis ensuite à Ctrl+Alt+E par l'utilisateur (clavier sans AltGr) : ce choix est conservé.
            store.Update(x => x.Edit.HotKey = EditSettings.LegacyDefaultHotKey);
            store.SaveNow();
        }

        using var reloaded = SettingsStore.Load(PathOf);
        Assert.Equal(EditSettings.LegacyDefaultHotKey, reloaded.Current.Edit.HotKey);
    }

    [Fact]
    public void Version2_CustomHotKey_IsKept()
    {
        File.WriteAllText(PathOf, """{ "version": 2, "edit": { "hotKey": "Ctrl+Alt+H" } }""");
        using var store = SettingsStore.Load(PathOf);
        Assert.Equal("Ctrl+Alt+H", store.Current.Edit.HotKey);
        Assert.Equal(AppSettings.CurrentVersion, store.Current.Version);
    }

    [Fact]
    public void CurrentVersion_IsLeftAsIs()
    {
        File.WriteAllText(PathOf, $$"""{ "version": {{AppSettings.CurrentVersion}}, "dock": { "enabled": false, "replaceTaskbar": false }, "edit": { "hotKey": "Ctrl+Alt+E" } }""");
        var before = File.ReadAllText(PathOf);
        using var store = SettingsStore.Load(PathOf);
        Assert.False(store.Current.Dock.Enabled);
        Assert.False(store.Current.Dock.ReplaceTaskbar);
        Assert.Equal("Ctrl+Alt+E", store.Current.Edit.HotKey);
        Assert.Equal(before, File.ReadAllText(PathOf));
    }
}
