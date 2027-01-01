using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Haayaa.Core.Hue;
using Haayaa.Host.Diagnostics;

namespace Haayaa.Core.Tests;

public class HueColorsTests
{
    private static (int R, int G, int B) Parts(string color) =>
        (Convert.ToInt32(color[1..3], 16), Convert.ToInt32(color[3..5], 16), Convert.ToInt32(color[5..7], 16));

    [Fact]
    public void FromXy_WhitePoint_IsWhite()
    {
        var (r, g, b) = Parts(HueColors.FromXy(0.3127, 0.3290));
        Assert.All(new[] { r, g, b }, c => Assert.InRange(c, 250, 255));
    }

    [Theory]
    [InlineData(0.675, 0.322, 'R')] // limites d'une ampoule Hue
    [InlineData(0.17, 0.7, 'G')]
    [InlineData(0.153, 0.048, 'B')]
    public void FromXy_PureColors_KeepTheirHue(double x, double y, char expected)
    {
        var (r, g, b) = Parts(HueColors.FromXy(x, y));
        var strongest = new[] { ('R', r), ('G', g), ('B', b) }.MaxBy(c => c.Item2);
        Assert.Equal(expected, strongest.Item1);
        Assert.Equal(255, strongest.Item2);
    }

    [Fact]
    public void FromMirek_GoesFromCoolToWarm()
    {
        var cool = Parts(HueColors.FromMirek(153));
        var warm = Parts(HueColors.FromMirek(500));
        Assert.True(cool.B > 240, "blanc froid");
        Assert.True(warm is { R: 255, B: < 80 }, "blanc chaud");
    }

    [Fact]
    public void UnusableValues_StayValidColors()
    {
        Assert.Equal("#ffffff", HueColors.FromXy(0.3, 0));
        Assert.Matches("^#[0-9a-f]{6}$", HueColors.FromMirek(0));
        Assert.Matches("^#[0-9a-f]{6}$", HueColors.FromXy(1, 1));
    }
}

public class HueHomeTests
{
    private static JsonArray Json(string json) => JsonNode.Parse(json)!.AsArray();

    private static HueHome Home(string json)
    {
        var home = new HueHome();
        home.Load(Json(json));
        return home;
    }

    private const string TwoRooms = """
        [
          {"type":"room","id":"r1","metadata":{"name":"Chambre"},"children":[{"rid":"d1","rtype":"device"},{"rid":"capteur","rtype":"device"}],"services":[{"rid":"g1","rtype":"grouped_light"}]},
          {"type":"room","id":"r2","metadata":{"name":"Salon"},"children":[{"rid":"d2","rtype":"device"}],"services":[{"rid":"g2","rtype":"grouped_light"}]},
          {"type":"room","id":"r3","metadata":{"name":"Cave (capteur seul)"},"children":[{"rid":"capteur","rtype":"device"}],"services":[{"rid":"g3","rtype":"grouped_light"}]},
          {"type":"zone","id":"z1","metadata":{"name":"Lampes de chevet"},"children":[{"rid":"l1","rtype":"light"}],"services":[{"rid":"g4","rtype":"grouped_light"}]},
          {"type":"bridge_home","id":"h","children":[],"services":[{"rid":"g5","rtype":"grouped_light"}]},
          {"type":"light","id":"l1","owner":{"rid":"d1","rtype":"device"}},
          {"type":"light","id":"l1b","owner":{"rid":"d1","rtype":"device"}},
          {"type":"light","id":"l2","owner":{"rid":"d2","rtype":"device"}},
          {"type":"grouped_light","id":"g1","on":{"on":true},"dimming":{"brightness":41.6}},
          {"type":"grouped_light","id":"g2","on":{"on":false}},
          {"type":"entertainment_configuration","id":"e","status":"inactive","light_services":[{"rid":"l2","rtype":"light"}]}
        ]
        """;

    [Fact]
    public void Describe_ListsRoomsWithLights_EntertainmentAreaFirst()
    {
        var rooms = Home(TwoRooms).Describe();
        Assert.Equal(new[] { "Salon", "Chambre", "Lampes de chevet", "Toute la maison" }, rooms.Select(r => r.Name));
        Assert.Equal(new[] { 1, 2, 1, 3 }, rooms.Select(r => r.Lights));
        var bedroom = rooms.Single(r => r.Id == "r1");
        Assert.True(bedroom.On);
        Assert.Equal(42, bedroom.Brightness);
        Assert.False(rooms[0].On);
        Assert.Equal(0, rooms[0].Brightness);
    }

    [Fact]
    public void Describe_SingleRoom_HasNoWholeHome()
    {
        var rooms = Home("""
            [
              {"type":"room","id":"r","metadata":{"name":"Bureau"},"children":[{"rid":"d","rtype":"device"}],"services":[{"rid":"g","rtype":"grouped_light"}]},
              {"type":"bridge_home","id":"h","children":[],"services":[{"rid":"gh","rtype":"grouped_light"}]},
              {"type":"light","id":"l","owner":{"rid":"d","rtype":"device"}}
            ]
            """).Describe();
        Assert.Equal("Bureau", Assert.Single(rooms).Name);
    }

    [Fact]
    public void Apply_ChangesOnlyWhatTheEventGives()
    {
        var home = Home(TwoRooms);
        home.Apply(Json("""
            [
              {"type":"update","data":[{"id":"g1","type":"grouped_light","dimming":{"brightness":10}},{"id":"inconnue","type":"light","on":{"on":true}}]},
              {"type":"update","data":[{"id":"e","type":"entertainment_configuration","status":"active"}]},
              {"type":"error","data":[{"error":"sans importance"}]}
            ]
            """));
        var rooms = home.Describe();
        Assert.Equal((true, 10), rooms.Where(r => r.Id == "r1").Select(r => (r.On, r.Brightness)).Single());
        Assert.True(rooms.Single(r => r.Id == "r2").Syncing);
        Assert.False(rooms.Single(r => r.Id == "r1").Syncing);
        Assert.Equal(new[] { "e" }, home.ActiveStreams("r2"));
        Assert.Empty(home.ActiveStreams("r1"));
    }

    [Fact]
    public void Apply_AddsAndRemovesResources()
    {
        var home = Home(TwoRooms);
        home.Apply(Json("""
            [
              {"type":"add","data":[{"id":"s","type":"scene","metadata":{"name":"Nuit"},"group":{"rid":"r1","rtype":"room"},"status":{"active":"inactive"}}]},
              {"type":"delete","data":[{"id":"r2","type":"room"}]}
            ]
            """));
        var rooms = home.Describe();
        Assert.DoesNotContain(rooms, r => r.Id == "r2");
        Assert.Equal("Nuit", Assert.Single(rooms.Single(r => r.Id == "r1").Scenes).Name);
        Assert.Equal("r1", home.RoomOfScene("s"));
        Assert.Null(home.RoomOfScene("r1")); // une pièce n'est pas une scène
    }
}

public class HueBridgeTrustTests
{
    /// <summary>Même fin pour tous : un certificat ne peut pas durer plus longtemps que celui de son autorité.</summary>
    private static readonly DateTimeOffset s_end = DateTimeOffset.UtcNow.AddDays(1);

    private static X509Certificate2 Create(string name, X509Certificate2? issuer = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        var start = s_end.AddDays(-2);
        if (issuer is not null)
        {
            return request.Create(issuer, start, s_end, new byte[] { 1, 2, 3 });
        }

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(start, s_end);
    }

    [Fact]
    public void Roots_AreTheTwoPhilipsHueAuthorities()
    {
        Assert.Equal(
            new[]
            {
                "F0BD8E6509E82F774D63BC009D5388C969FE3DCF7D6D541D6351B72B898D8ACF", // root-bridge
                "D8B89448B2AF8E1676185AC07219EE9DCBC8F01C122A026A2A4B7B5CFE0328B8", // Hue Root CA 01
            },
            HueBridgeTrust.Roots.Select(HueBridgeTrust.Fingerprint));
    }

    [Fact]
    public void IsSignedBy_AcceptsOnlyTheAuthority()
    {
        using var authority = Create("autorite");
        using var other = Create("autorite");
        using var bridge = Create("001788fffe000001", authority);
        Assert.True(HueBridgeTrust.IsSignedBy(bridge, new X509Certificate2Collection(authority)));
        Assert.False(HueBridgeTrust.IsSignedBy(bridge, new X509Certificate2Collection(other)));
        Assert.False(HueBridgeTrust.IsSignedBy(bridge, HueBridgeTrust.Roots));
    }

    [Fact]
    public void IsNamed_ComparesTheBridgeId()
    {
        using var bridge = Create("001788fffe00abcd");
        Assert.True(HueBridgeTrust.IsNamed(bridge, "001788FFFE00ABCD"));
        Assert.False(HueBridgeTrust.IsNamed(bridge, "001788fffe00abce"));
    }
}

/// <summary>Pont et Hue Sync réunis, avec une fausse maison (vrais HTTPS et WebSocket locaux).</summary>
public sealed class HueControllerTests : IDisposable
{
    private readonly HueTestHome _home = new();
    private readonly HueController _hue;

    public HueControllerTests()
    {
        _hue = _home.CreateController(fast: true);
    }

    private HueRoom Office => _hue.Current.Bridge!.Rooms.Single(r => r.Id == HueBridgeSimulator.Office);

    public void Dispose()
    {
        _hue.Dispose();
        _home.Dispose();
    }

    private async Task Until(Func<HueState, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition(_hue.Current))
        {
            Assert.True(DateTime.UtcNow < deadline, $"délai dépassé : {System.Text.Json.JsonSerializer.Serialize(_hue.Current)}");
            await Task.Delay(10);
        }
    }

    private Task UntilBridge(string status) => Until(s => s.Bridge?.Status == status);

    private async Task Link()
    {
        _hue.Start();
        await UntilBridge("none");
        _hue.Bridge.Link();
        await UntilBridge("connected");
    }

    private async Task LinkAndSync()
    {
        await Link();
        await Until(s => s.Sync?.Status == "ready");
        Assert.True(await _hue.Sync.StartSyncAsync("music"));
        await Until(_ => Office.Syncing);
    }

    [Fact]
    public async Task Link_WaitsForTheButton_ThenShowsTheHome()
    {
        _home.Bridge.PressAtRequest = 3;
        _hue.Start();
        await UntilBridge("none");
        Assert.Empty(_hue.Current.Bridge!.Rooms);

        _hue.Bridge.Link();
        await UntilBridge("press");
        Assert.Null(_home.Account);
        await UntilBridge("connected");

        Assert.Equal(new[] { "Bureau", "Salon", "Toute la maison" }, _hue.Current.Bridge.Rooms.Select(r => r.Name));
        Assert.Equal((2, true, 70, false), (Office.Lights, Office.On, Office.Brightness, Office.Syncing));
        Assert.Equal(new[] { "Aurore boréale", "Coucher de soleil sur la savane", "Lecture" }, Office.Scenes.Select(s => s.Name));
        Assert.Equal(new[] { 3, 2, 1 }, Office.Scenes.Select(s => s.Colors.Count));
        Assert.Equal("Lecture", Office.Scenes.Single(s => s.Active).Name);
        Assert.NotNull(_home.Account!.Certificate); // certificat signé par le pont lui-même : empreinte retenue
    }

    [Fact]
    public async Task Link_ButtonNotPressed_ExpiresThenCanBeRetried()
    {
        _home.Bridge.PressAtRequest = int.MaxValue;
        _hue.Start();
        await UntilBridge("none");
        _hue.Bridge.Link();
        await UntilBridge("expired");
        Assert.Null(_home.Account);

        _home.Bridge.PressAtRequest = 1;
        _hue.Bridge.Link();
        await UntilBridge("connected");
    }

    [Fact]
    public async Task Link_NoBridgeOnTheNetwork()
    {
        _home.Visible = () => Array.Empty<HueBridgeAddress>();
        _hue.Start();
        await UntilBridge("none");
        _hue.Bridge.Link();
        await UntilBridge("notFound");
    }

    [Fact]
    public async Task CancelLink_ForgetsTheAttempt()
    {
        _home.Bridge.PressAtRequest = int.MaxValue;
        _hue.Start();
        await UntilBridge("none");
        _hue.Bridge.Link();
        await UntilBridge("press");
        _hue.Bridge.CancelLink();
        Assert.Equal("none", _hue.Current.Bridge!.Status);
    }

    [Fact]
    public async Task Unlink_ForgetsTheBridge()
    {
        await Link();
        _hue.Bridge.Unlink();
        await UntilBridge("none");
        Assert.Null(_home.Account);
        Assert.Empty(_hue.Current.Bridge!.Rooms);
        Assert.False(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
    }

    [Fact]
    public async Task SetLights_SwitchesTheRoom()
    {
        await Link();
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
        Assert.False(Office.On); // affiché aussitôt, sans attendre l'événement du pont
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, true, null));
        Assert.True(Office.On);
        Assert.Equal(new[] { "lumieres-bureau {\"on\":{\"on\":false}}", "lumieres-bureau {\"on\":{\"on\":true}}" }, _home.Bridge.Commands);
    }

    [Fact]
    public async Task SetLights_ReturnsOnceAccepted_WithoutWaitingForTheNextSlot()
    {
        using var hue = _home.CreateController(fast: true, commandInterval: TimeSpan.FromMinutes(1));
        hue.Start();
        hue.Bridge.Link();
        while (hue.Current.Bridge?.Status != "connected")
        {
            await Task.Delay(10);
        }

        Assert.True(await hue.SetLightsAsync(HueBridgeSimulator.Office, false, null).WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.True(await hue.RecallSceneAsync("scene-aurore").WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task SetLights_UnknownRoom_IsRefused()
    {
        await Link();
        Assert.False(await _hue.SetLightsAsync("../config", true, null));
        Assert.False(await _hue.RecallSceneAsync(HueBridgeSimulator.Office));
        Assert.Empty(_home.Bridge.Commands);
    }

    [Fact]
    public async Task SetBrightness_WhileSliding_SendsFewCommands_AndEndsOnTheLast()
    {
        await Link();
        for (var value = 30; value <= 90; value++)
        {
            _ = _hue.SetLightsAsync(HueBridgeSimulator.Office, null, value);
            await Task.Delay(4);
        }

        _ = _hue.SetLightsAsync(HueBridgeSimulator.Office, null, 12);
        await Until(_ => Office.Brightness == 12);
        await Task.Delay(300);
        Assert.Equal(12, Office.Brightness);
        Assert.InRange(_home.Bridge.Commands.Count, 2, 15); // 62 valeurs, une commande par intervalle
        Assert.DoesNotContain(_home.Bridge.Commands, c => c.Contains("\"on\"")); // pièce déjà allumée : on n'allume pas le reste
    }

    [Fact]
    public async Task SetBrightness_RoomOff_SwitchesItOn()
    {
        await Link();
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Lounge, null, 40));
        Assert.Equal("""lumieres-salon {"on":{"on":true},"dimming":{"brightness":40}}""", Assert.Single(_home.Bridge.Commands));
    }

    [Fact]
    public async Task RecallScene_ActivatesItAlone()
    {
        await Link();
        Assert.True(await _hue.RecallSceneAsync("scene-aurore"));
        Assert.Equal("Aurore boréale", Office.Scenes.Single(s => s.Active).Name);
        Assert.Equal("""scene-aurore {"recall":{"action":"active"}}""", Assert.Single(_home.Bridge.Commands));
    }

    [Fact]
    public async Task ChangesMadeElsewhere_AreReported()
    {
        await Link();
        _home.Bridge.Change(HueBridgeSimulator.OfficeLights, """{"on":{"on":false}}"""); // interrupteur mural
        await Until(_ => !Office.On);
    }

    [Fact]
    public async Task SwitchingOff_WhileSyncing_StopsTheSyncFirst()
    {
        await LinkAndSync();
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
        await Until(s => s.Sync?.Status == "ready" && !Office.On && !Office.Syncing);
        Assert.Contains(_home.HueSync.Commands, c => c.Contains("stop_sync"));
        _home.Bridge.Change(HueBridgeSimulator.Office, "{}"); // dernier événement : plus rien ne doit rallumer
        await Task.Delay(100);
        Assert.False(Office.On);
    }

    [Fact]
    public async Task Scene_WhileSyncing_StopsTheSyncFirst()
    {
        await LinkAndSync();
        Assert.True(await _hue.RecallSceneAsync("scene-savane"));
        await Until(s => s.Sync?.Status == "ready");
        await Until(_ => Office.Scenes.SingleOrDefault(s => s.Active)?.Id == "scene-savane");
    }

    [Fact]
    public async Task OtherRoom_WhileSyncing_KeepsTheSync()
    {
        await LinkAndSync();
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Lounge, true, null));
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Lounge, false, null));
        Assert.Equal("syncing", _hue.Current.Sync!.Status);
        Assert.DoesNotContain(_home.HueSync.Commands, c => c.Contains("stop_sync"));
    }

    [Fact]
    public async Task SyncFromAnotherDevice_IsStoppedThroughTheBridge()
    {
        _home.Presence = HueSyncPresence.Closed;
        await Link();
        _home.Bridge.SetStreaming(true); // boîtier HDMI, téléviseur…
        await Until(_ => Office.Syncing);
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
        await Until(_ => !Office.On && !Office.Syncing);
        Assert.StartsWith("divertissement-bureau {\"action\":\"stop\"}", _home.Bridge.Commands[0]);
    }

    [Fact]
    public async Task BridgeUnplugged_ThenBack()
    {
        await Link();
        _home.Bridge.Close();
        await UntilBridge("unreachable");
        Assert.False(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
        _home.Bridge.Open();
        await UntilBridge("connected");
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
    }

    [Fact]
    public async Task BridgeChangesAddress_IsFoundAgain()
    {
        await Link();
        var before = _home.Account!.Address;
        _home.Bridge.Move();
        await Until(s => s.Bridge?.Status == "connected" && _home.Account!.Address != before);
        Assert.True(await _hue.SetLightsAsync(HueBridgeSimulator.Office, false, null));
    }

    [Fact]
    public async Task KeyErasedOnTheBridge_AsksToLinkAgain()
    {
        await Link();
        _home.Bridge.ForgetKeys();
        _home.Bridge.Close();
        _home.Bridge.Open();
        await UntilBridge("refused");
        _hue.Bridge.Link();
        await UntilBridge("connected");
    }

    [Fact]
    public async Task Impostor_AtTheSameAddress_NeverReceivesTheKey()
    {
        await Link();
        _home.Bridge.Close();
        using var impostor = new HueBridgeSimulator().Open(_home.Bridge.Port); // même nom, autre certificat
        await UntilBridge("unreachable");
        await Task.Delay(300);
        Assert.Equal(0, impostor.KeysSeen);
    }

    [Fact]
    public async Task Restart_ReconnectsWithoutLinkingAgain()
    {
        await Link();
        _hue.Stop();
        Assert.Null(_hue.Current.Bridge);
        _hue.Start();
        await UntilBridge("connected");
    }
}
