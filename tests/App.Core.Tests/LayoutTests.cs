using Haayaa.Core.Layout;

namespace Haayaa.Core.Tests;

public class LayoutGeometryTests
{
    [Theory]
    [InlineData(13, 8, 16)]
    [InlineData(11, 8, 8)]
    [InlineData(13.4, 1, 13)]
    [InlineData(-5, 16, 0)]
    public void Snap_RoundsToGrid(double value, double grid, double expected)
    {
        Assert.Equal(expected, LayoutGeometry.Snap(value, grid), 6);
    }

    [Fact]
    public void ClampToArea_MovesRectangleInside_AndShrinksIfTooBig()
    {
        var area = new RectD(0, 0, 1920, 1080);
        Assert.Equal(new RectD(1620, 880, 300, 200), LayoutGeometry.ClampToArea(new RectD(1800, 1000, 300, 200), area));
        Assert.Equal(new RectD(0, 0, 300, 200), LayoutGeometry.ClampToArea(new RectD(-50, -20, 300, 200), area));
        Assert.Equal(new RectD(0, 0, 1920, 1080), LayoutGeometry.ClampToArea(new RectD(100, 100, 5000, 3000), area));
    }

    [Fact]
    public void ClampSize_RespectsBounds()
    {
        Assert.Equal((120d, 80d), LayoutGeometry.ClampSize(50, 20, 120, 80, 600, 400));
        Assert.Equal((600d, 400d), LayoutGeometry.ClampSize(900, 900, 120, 80, 600, 400));
        Assert.Equal((200d, 150d), LayoutGeometry.ClampSize(200, 150, 120, 80, 600, 400));
        Assert.Equal((300d, 300d), LayoutGeometry.ClampSize(100, 100, 300, 300, 200, 200)); // max < min : le min l'emporte
    }

    [Fact]
    public void Rescale_KeepsRelativePosition()
    {
        // Widget collé au bord droit et en bas d'un écran 1920x1080, l'écran passe en 2560x1440.
        var r = LayoutGeometry.Rescale(new RectD(1620, 880, 300, 200), 1920, 1080, 2560, 1440);
        Assert.Equal(new RectD(2260, 1240, 300, 200), r);

        // Au centre : reste au centre.
        var c = LayoutGeometry.Rescale(new RectD(810, 440, 300, 200), 1920, 1080, 2560, 1440);
        Assert.Equal(1130, c.X);
        Assert.Equal(620, c.Y);
    }

    [Fact]
    public void Rescale_ToSmallerScreen_StaysVisible()
    {
        var r = LayoutGeometry.Rescale(new RectD(3000, 1800, 400, 300), 3840, 2160, 1280, 720);
        Assert.True(r.Right <= 1280 && r.Bottom <= 720 && r.X >= 0 && r.Y >= 0);
        Assert.Equal(400, r.Width);
    }

    [Fact]
    public void FindFreeSpot_AvoidsOccupiedAreas()
    {
        var area = new RectD(0, 0, 1920, 1080);
        var occupied = new List<RectD> { new(16, 16, 400, 300), new(432, 16, 400, 300) };
        var spot = LayoutGeometry.FindFreeSpot(300, 200, area, occupied);
        Assert.DoesNotContain(occupied, o => o.Intersects(spot));
        Assert.True(spot.X >= 0 && spot.Right <= area.Right && spot.Y >= 0 && spot.Bottom <= area.Bottom);
    }

    [Fact]
    public void FindFreeSpot_UsesPreferredPositionWhenFree()
    {
        var spot = LayoutGeometry.FindFreeSpot(300, 200, new RectD(0, 0, 1920, 1080), new List<RectD>(),
            preferred: new RectD(700, 500, 0, 0));
        Assert.Equal(new RectD(700, 500, 300, 200), spot);
    }

    [Fact]
    public void FindFreeSpot_FullArea_FallsBackInsideArea()
    {
        var area = new RectD(0, 0, 800, 600);
        var spot = LayoutGeometry.FindFreeSpot(300, 200, area, new List<RectD> { area });
        Assert.True(spot.X >= 0 && spot.Right <= area.Right && spot.Y >= 0 && spot.Bottom <= area.Bottom);
    }
}

public class LayoutStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static WidgetPlacement P(string id, string widget = "haayaa.clock") =>
        new() { InstanceId = id, WidgetId = widget, X = 10, Y = 20, Width = 300, Height = 200 };

    [Fact]
    public void MissingFile_IsNewAndEmpty()
    {
        using var store = LayoutStore.Load(_dir.Combine("layout.json"));
        Assert.True(store.IsNew);
        Assert.Empty(store.AllPlacements());
    }

    [Fact]
    public void AddFindRemoveRestore()
    {
        using var store = LayoutStore.Load(_dir.Combine("layout.json"));
        store.Add("ecranA", P("a1"));
        store.Add("ecranA", P("a2"));
        store.Add("ecranB", P("b1"));

        Assert.Equal("ecranB", store.Find("b1")!.Value.MonitorKey);
        var removed = store.Remove("a1")!.Value;
        Assert.Equal(("ecranA", 0), (removed.MonitorKey, removed.Index));
        Assert.Null(store.Find("a1"));
        Assert.Null(store.Remove("a1"));

        store.Restore(removed.MonitorKey, removed.Placement, removed.Index);
        Assert.Equal(new[] { "a1", "a2" }, store.GetOrAddMonitor("ecranA").Widgets.Select(w => w.InstanceId));
    }

    [Fact]
    public void MoveAndBringToFront()
    {
        using var store = LayoutStore.Load(_dir.Combine("layout.json"));
        store.Add("ecranA", P("a1"));
        store.Add("ecranA", P("a2"));
        store.BringToFront("a1");
        Assert.Equal(new[] { "a2", "a1" }, store.GetOrAddMonitor("ecranA").Widgets.Select(w => w.InstanceId));

        store.Move("a1", "ecranB");
        Assert.Equal("ecranB", store.Find("a1")!.Value.MonitorKey);
        Assert.Single(store.GetOrAddMonitor("ecranA").Widgets);
    }

    [Fact]
    public void MonitorKeys_AreCaseInsensitive()
    {
        using var store = LayoutStore.Load(_dir.Combine("layout.json"));
        store.Add(@"\\?\DISPLAY#ABC", P("a1"));
        store.Add(@"\\?\display#abc", P("a2"));
        Assert.Single(store.Document.Monitors);
    }

    [Fact]
    public void SaveAndReload_KeepsEverything_IncludingDisconnectedMonitors()
    {
        var path = _dir.Combine("layout.json");
        using (var store = LayoutStore.Load(path))
        {
            store.Add("ecranA", P("a1"));
            var b = store.GetOrAddMonitor("ecranB");
            b.Name = "Écran secondaire";
            b.LastWidth = 2560;
            store.Add("ecranB", P("b1", "haayaa.weather"));
            store.SaveNow();
        }

        using var reloaded = LayoutStore.Load(path);
        Assert.False(reloaded.IsNew);
        Assert.Equal(2, reloaded.AllPlacements().Count);
        var b1 = reloaded.Find("b1")!.Value;
        Assert.Equal(("ecranB", "haayaa.weather", 300d), (b1.MonitorKey, b1.Placement.WidgetId, b1.Placement.Width));
        Assert.Equal("Écran secondaire", reloaded.Document.Monitors["ecranB"].Name);
        Assert.Equal(2560, reloaded.Document.Monitors["ecranB"].LastWidth);
    }

    [Fact]
    public void Load_DropsInvalidEntries()
    {
        var path = _dir.Combine("layout.json");
        File.WriteAllText(path, """
            {
              "version": 1,
              "monitors": {
                "ecranA": { "widgets": [
                  { "instanceId": "ok1", "widgetId": "haayaa.clock", "x": 0, "y": 0, "width": 200, "height": 100 },
                  { "instanceId": "../evil", "widgetId": "haayaa.clock" },
                  { "instanceId": "", "widgetId": "haayaa.clock" },
                  { "instanceId": "ok2" }
                ] },
                "ecranB": { "widgets": null }
              }
            }
            """);
        using var store = LayoutStore.Load(path);
        Assert.Equal(new[] { "ok1" }, store.AllPlacements().Select(p => p.Placement.InstanceId));
    }

    [Fact]
    public void CorruptedFile_IsBackedUp_AndLayoutStartsEmpty()
    {
        var path = _dir.Combine("layout.json");
        File.WriteAllText(path, "{ cassé");
        using var store = LayoutStore.Load(path);
        Assert.Empty(store.AllPlacements());
        Assert.Single(Directory.EnumerateFiles(_dir.Path, "layout.json.corrupt-*"));
    }

    [Theory]
    [InlineData("47ac92e10be5", true)]
    [InlineData("test-clock", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("..", false)]
    [InlineData("é", false)]
    public void InstanceIds_AreFileNameSafe(string id, bool valid)
    {
        Assert.Equal(valid, LayoutStore.IsValidInstanceId(id));
    }
}
