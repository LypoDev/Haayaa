using System.Text.Json;
using Haayaa.Core.Hue;
using Haayaa.Host.Diagnostics;

namespace Haayaa.Core.Tests;

public class HueSyncMessagesTests
{
    private static string Update(string data) => "{\"event\":\"app_state_update\", \"data\":" + data + "}";

    [Fact]
    public void ParseState_ReadsTheStateAnnouncedByHueSync()
    {
        var state = HueSyncMessages.ParseState(Update("""{"state":"syncing", "mode":"music", "intensity":"high", "bri":56}"""));
        Assert.Equal(new HueSyncState(HueSyncActivity.Syncing, "music", "high", 56), state);
    }

    [Theory]
    [InlineData("bridge_disconnected", HueSyncActivity.NoBridge)]
    [InlineData("bridge_connected", HueSyncActivity.Ready)]
    public void ParseState_ReadsTheActivity(string text, HueSyncActivity expected) =>
        Assert.Equal(expected, HueSyncMessages.ParseState(Update($"{{\"state\":\"{text}\"}}"))!.Activity);

    [Fact]
    public void ParseState_ScenesHaveNoIntensity()
    {
        var state = HueSyncMessages.ParseState(Update("""{"state":"bridge_connected", "mode":"scenes", "intensity":"none", "bri":10}"""));
        Assert.Equal(new HueSyncState(HueSyncActivity.Ready, "scenes", null, 10), state);
    }

    [Fact]
    public void ParseState_IgnoresUnknownValues()
    {
        var state = HueSyncMessages.ParseState(Update("""{"state":"syncing", "mode":"karaoke", "intensity":4, "bri":"fort", "plus":{}}"""));
        Assert.Equal(new HueSyncState(HueSyncActivity.Syncing, null, null, null), state);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(250, 100)]
    public void ParseState_KeepsBrightnessInRange(int announced, int expected) =>
        Assert.Equal(expected, HueSyncMessages.ParseState(Update($"{{\"state\":\"syncing\", \"bri\":{announced}}}"))!.Brightness);

    [Theory]
    [InlineData("")]
    [InlineData("pas du JSON")]
    [InlineData("[]")]
    [InlineData("""{"event":"autre", "data":{"state":"syncing"}}""")]
    [InlineData("""{"event":"app_state_update"}""")]
    [InlineData("""{"event":"app_state_update", "data":{"state":"inconnu"}}""")]
    public void ParseState_IgnoresOtherMessages(string json) => Assert.Null(HueSyncMessages.ParseState(json));

    [Fact]
    public void Commands_AreTheOnesHueSyncExpects()
    {
        Assert.Equal("""{"command":"start_sync","data":{"mode":"music"}}""", HueSyncMessages.StartSync("music"));
        Assert.Equal("""{"command":"stop_sync"}""", HueSyncMessages.StopSync());
        Assert.Equal("""{"command":"set_app_mode","data":{"mode":"video"}}""", HueSyncMessages.SetMode("video"));
        Assert.Equal("""{"command":"set_intensity","data":{"intensity":"subtle"}}""", HueSyncMessages.SetIntensity("subtle"));
        Assert.Equal("""{"command":"inc_bri","data":{"step":-5}}""", HueSyncMessages.ChangeBrightness(-5));
    }
}

/// <summary>Liaison complète avec un faux Hue Sync (vrai WebSocket local).</summary>
public sealed class HueSyncLinkTests : IDisposable
{
    private readonly HueSyncSimulator _hueSync = new HueSyncSimulator().Open();
    private readonly HueSyncLink _link;
    private HueSyncPresence _presence = HueSyncPresence.Running;

    public HueSyncLinkTests()
    {
        _link = new HueSyncLink(() => _presence, _hueSync.Port, TimeSpan.FromMilliseconds(200));
    }

    public void Dispose()
    {
        _link.Dispose();
        _hueSync.Dispose();
    }

    private async Task Until(Func<HueSyncStatus?, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition(_link.Current))
        {
            Assert.True(DateTime.UtcNow < deadline, $"délai dépassé, dernier état : {_link.Current}");
            await Task.Delay(10);
        }
    }

    private async Task Connect()
    {
        _link.Start();
        await Until(s => s?.Status == "ready");
    }

    private IEnumerable<string?> Sent => _hueSync.Commands.Select(c => JsonDocument.Parse(c).RootElement.GetProperty("command").GetString());

    [Fact]
    public async Task Start_ReportsTheStateOfHueSync()
    {
        await Connect();
        Assert.Equal(new HueSyncStatus("ready", "video", "moderate", 56), _link.Current);
        Assert.Empty(_hueSync.Commands);
    }

    [Theory]
    [InlineData(HueSyncPresence.Missing, "missing")]
    [InlineData(HueSyncPresence.Closed, "closed")]
    public async Task Start_TellsWhenHueSyncIsNotRunning(HueSyncPresence presence, string expected)
    {
        _presence = presence;
        _link.Start();
        await Until(s => s?.Status == expected);
    }

    [Theory]
    [InlineData(HueSyncPresence.Running, "locked")]
    [InlineData(HueSyncPresence.Starting, "starting")]
    public async Task Start_TellsWhenHueSyncDoesNotListen_ThenConnects(HueSyncPresence presence, string expected)
    {
        _presence = presence;
        _hueSync.Close();
        _link.Start();
        await Until(s => s?.Status == expected);

        _hueSync.Open(); // l'utilisateur active « Commande tierce »
        await Until(s => s?.Status == "ready");
    }

    [Fact]
    public async Task HueSyncRestarts_LinkFollows()
    {
        await Connect();
        _presence = HueSyncPresence.Closed;
        _hueSync.Close();
        await Until(s => s?.Status == "closed");
        Assert.False(await _link.StartSyncAsync("music"));

        _presence = HueSyncPresence.Running;
        _hueSync.Open();
        await Until(s => s?.Status == "ready");
        Assert.True(await _link.StartSyncAsync("music"));
    }

    [Fact]
    public async Task ChangesMadeInHueSync_AreReported()
    {
        await Connect();
        _hueSync.Change(mode: "scenes");
        await Until(s => s is { Mode: "scenes", Intensity: null });
        _hueSync.Change(state: "bridge_disconnected");
        await Until(s => s?.Status == "noBridge");
    }

    [Fact]
    public async Task StartSync_UsesTheMode_AndKeepsItsIntensity()
    {
        await Connect();
        Assert.True(await _link.StartSyncAsync("games"));
        Assert.Equal(new HueSyncStatus("syncing", "games", "high", 56), _link.Current); // déjà annoncé quand la commande se termine
    }

    [Fact]
    public async Task StartSync_WithoutMode_UsesTheLastOne()
    {
        await Connect();
        _hueSync.Change(mode: "music");
        await Until(s => s?.Mode == "music");
        _hueSync.Change(mode: "scenes"); // n'est pas un mode de synchronisation
        await Until(s => s?.Mode == "scenes");

        Assert.True(await _link.StartSyncAsync(null));
        await Until(s => s is { Status: "syncing", Mode: "music" });
    }

    [Fact]
    public async Task StartSync_WhileSyncing_ChangesTheModeWithoutStopping()
    {
        await Connect();
        await _link.StartSyncAsync("video");
        Assert.True(await _link.StartSyncAsync("music"));
        await Until(s => s is { Status: "syncing", Mode: "music" });
        Assert.Single(Sent, "start_sync");
        Assert.DoesNotContain("stop_sync", Sent);
    }

    [Fact]
    public async Task SetIntensity_OnlyWhileSyncing()
    {
        await Connect();
        Assert.False(await _link.SetIntensityAsync("extreme"));
        Assert.Empty(_hueSync.Commands);

        await _link.StartSyncAsync("music");
        Assert.True(await _link.SetIntensityAsync("extreme"));
        Assert.Equal("extreme", _link.Current!.Intensity);
    }

    [Fact]
    public async Task HueSyncClosing_EndsTheCommandInProgress()
    {
        _hueSync.Change(state: "bridge_disconnected"); // « démarrer » reste alors sans réponse
        _link.Start();
        await Until(s => s?.Status == "noBridge");
        var start = _link.StartSyncAsync("music");
        await Task.Delay(50);
        _hueSync.Close();
        Assert.False(await start.WaitAsync(TimeSpan.FromSeconds(3))); // sans attendre le délai complet
    }

    [Fact]
    public async Task StopSync_StopsOnce()
    {
        await Connect();
        await _link.StartSyncAsync("music");
        Assert.True(await _link.StopSyncAsync());
        await Until(s => s?.Status == "ready");
        Assert.True(await _link.StopSyncAsync());
        Assert.Single(Sent, "stop_sync");
    }

    [Fact]
    public async Task SetBrightness_WhileSliding_EndsOnTheLastValue()
    {
        await Connect();
        for (var value = 60; value <= 90; value++)
        {
            _ = _link.SetBrightnessAsync(value);
            await Task.Delay(2);
        }

        await _link.SetBrightnessAsync(15);
        await Until(s => s?.Brightness == 15);
        await Task.Delay(200);
        Assert.Equal(15, _link.Current!.Brightness); // aucun écart en retard ne la fait dépasser
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task SetBrightness_ReachesTheLimits(int value)
    {
        await Connect();
        Assert.True(await _link.SetBrightnessAsync(value));
        Assert.Equal(value, _link.Current!.Brightness);
    }

    [Fact]
    public async Task Stop_LeavesTheLightsAsTheyAre()
    {
        await Connect();
        await _link.StartSyncAsync("music");
        _link.Stop();
        Assert.Null(_link.Current);
        Assert.False(await _link.StopSyncAsync());
        Assert.DoesNotContain("stop_sync", Sent);

        _link.Start(); // widget rechargé
        await Until(s => s is { Status: "syncing", Mode: "music" });
    }
}
