using System.Text.Json;
using System.Text.Json.Nodes;
using Haayaa.Core.Diagnostics;

namespace Haayaa.Core.Hue;

/// <summary>État du pont transmis aux widgets.</summary>
/// <param name="Status">
/// none (pas associé), searching (recherche du pont), press (l'utilisateur doit appuyer sur son bouton), notFound (aucun pont
/// trouvé), expired (bouton non pressé à temps), connecting, connected, unreachable (injoignable, nouveaux essais en cours)
/// ou refused (association à refaire).
/// </param>
/// <param name="Rooms">Pièces, zones et maison entière ; vide tant que le pont n'a pas répondu.</param>
public sealed record HueBridgeStatus(string Status, IReadOnlyList<HueRoom> Rooms);

/// <summary>Accès de la liaison au reste de Haayaa.</summary>
public sealed class HueBridgeLinkOptions
{
    /// <summary>Pont associé (null : aucun).</summary>
    public required Func<HueBridgeAccount?> Load { get; init; }

    /// <summary>Retient le pont associé, ou l'oublie (null).</summary>
    public required Action<HueBridgeAccount?> Save { get; init; }

    /// <summary>Cherche les ponts ; vrai : aussi par Internet, si le réseau local ne donne rien.</summary>
    public required Func<bool, CancellationToken, Task<IReadOnlyList<HueBridgeAddress>>> Find { get; init; }

    /// <summary>Temps laissé à l'utilisateur pour appuyer sur le bouton du pont.</summary>
    public TimeSpan LinkTime { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Premier délai avant un nouvel essai de connexion ; il double ensuite, jusqu'à 30 s.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Intervalle entre deux commandes groupées : Philips Hue en demande une par seconde au plus.</summary>
    public TimeSpan CommandInterval { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Liaison avec le pont Hue, maintenue tant qu'un widget la regarde : association par le bouton du pont, état des pièces et
/// des scènes tenu à jour en direct, commandes. Les widgets ne voient ni la clé ni l'adresse du pont.
/// </summary>
public sealed class HueBridgeLink : IDisposable
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly HueBridgeLinkOptions _options;
    private readonly object _gate = new();
    private readonly HueHome _home = new();
    private readonly Dictionary<string, RoomCommand> _commands = new(StringComparer.Ordinal);
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _linking;
    private HueBridgeClient? _client;
    private string? _status;
    private string? _linkStatus;
    private string? _announced;

    public HueBridgeLink(HueBridgeLinkOptions options)
    {
        _options = options;
    }

    /// <summary>L'état a changé (fil du pool).</summary>
    public event Action? Changed;

    /// <summary>État courant (null : liaison arrêtée, ou pas encore connu).</summary>
    public HueBridgeStatus? Current
    {
        get
        {
            lock (_gate)
            {
                return (_linkStatus ?? _status) is { } status ? new HueBridgeStatus(status, _home.Describe()) : null;
            }
        }
    }

    /// <summary>Premier widget : se connecte au pont associé.</summary>
    public void Start()
    {
        CancellationTokenSource running;
        lock (_gate)
        {
            if (_running is not null)
            {
                return;
            }

            _running = running = new CancellationTokenSource();
        }

        _ = Task.Run(() => RunAsync(running));
    }

    /// <summary>Plus aucun widget : ferme la liaison (les lumières restent comme elles sont).</summary>
    public void Stop()
    {
        CancellationTokenSource?[] stopped;
        lock (_gate)
        {
            stopped = new[] { _running, _linking };
            _running = _linking = null;
            _client = null;
            _status = _linkStatus = _announced = null;
            _home.Load(new JsonArray());
        }

        foreach (var source in stopped)
        {
            source?.Cancel();
        }
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ Association

    /// <summary>Cherche le pont, puis attend que l'utilisateur appuie sur son bouton. L'état indique où on en est.</summary>
    public void Link()
    {
        CancellationTokenSource linking;
        lock (_gate)
        {
            if (_running is null || _linking is not null)
            {
                return;
            }

            _linking = linking = new CancellationTokenSource();
        }

        _ = Task.Run(() => LinkAsync(linking));
    }

    /// <summary>Abandonne l'association en cours.</summary>
    public void CancelLink()
    {
        CancellationTokenSource? linking;
        lock (_gate)
        {
            linking = _linking;
            _linking = null;
            _linkStatus = null;
        }

        linking?.Cancel();
        Announce();
    }

    /// <summary>Oublie le pont et sa clé.</summary>
    public void Unlink()
    {
        CancelLink();
        _options.Save(null);
        Log.Info("[hue] pont oublié");
        Restart();
    }

    private async Task LinkAsync(CancellationTokenSource linking)
    {
        var token = linking.Token;
        string? outcome = null;
        try
        {
            ReportLink(linking, "searching");
            var bridges = await _options.Find(true, token).ConfigureAwait(false);
            Log.Info($"[hue] association : {bridges.Count} pont(s) trouvé(s)");
            if (bridges.Count == 0)
            {
                outcome = "notFound";
                return;
            }

            ReportLink(linking, "press");
            outcome = "expired";
            for (var end = DateTime.UtcNow + _options.LinkTime; DateTime.UtcNow < end; await Task.Delay(_options.CommandInterval, token).ConfigureAwait(false))
            {
                // Plusieurs ponts dans la maison : celui dont on presse le bouton répond.
                foreach (var bridge in bridges)
                {
                    if (await RequestKeyAsync(bridge, token).ConfigureAwait(false) is { } account)
                    {
                        _options.Save(account);
                        Log.Info("[hue] pont associé");
                        outcome = null;
                        Restart();
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error("[hue] association interrompue", ex);
            outcome = "notFound";
        }
        finally
        {
            ReportLink(linking, outcome);
            lock (_gate)
            {
                _linking = _linking == linking ? null : _linking;
            }
        }
    }

    private static async Task<HueBridgeAccount?> RequestKeyAsync(HueBridgeAddress bridge, CancellationToken token)
    {
        try
        {
            using var client = new HueBridgeClient(bridge);
            return await client.RequestKeyAsync(token).ConfigureAwait(false) is { } key
                ? new HueBridgeAccount(bridge, key, client.UnsignedCertificate)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or HueBridgeRefusedException)
        {
            Log.Warn("[hue] association : " + ex.Message);
            return null;
        }
    }

    // ------------------------------------------------------------------ Connexion

    private void Restart()
    {
        CancellationTokenSource? running;
        lock (_gate)
        {
            running = _running;
            if (running is null)
            {
                return; // plus aucun widget
            }

            _running = null;
            _client = null;
            _home.Load(new JsonArray());
        }

        running.Cancel();
        Start();
    }

    private async Task RunAsync(CancellationTokenSource running)
    {
        var token = running.Token;
        var failures = 0;
        try
        {
            while (true)
            {
                if (_options.Load() is not { } account)
                {
                    Report(running, "none");
                    return;
                }

                try
                {
                    if (failures == 0 && Current?.Status != "connected")
                    {
                        Report(running, "connecting");
                    }

                    await FollowAsync(account, running, () => failures = 0).ConfigureAwait(false);
                }
                catch (HueBridgeRefusedException)
                {
                    Report(running, "refused");
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    Log.Debug("[hue] pont : " + ex.Message);
                }

                // Une coupure brève (redémarrage du pont) passe inaperçue ; au deuxième échec, on le dit.
                failures++;
                if (failures > 1)
                {
                    Report(running, "unreachable");
                }

                await Task.Delay(RetryDelay(failures), token).ConfigureAwait(false);
                if (failures % 4 == 2)
                {
                    await FollowNewAddressAsync(account, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Plus aucun widget, ou autre pont.
        }
        catch (Exception ex)
        {
            Log.Error("[hue] liaison avec le pont interrompue", ex);
        }
    }

    private TimeSpan RetryDelay(int failures)
    {
        var delay = _options.RetryDelay * Math.Pow(2, Math.Min(failures - 1, 6));
        return delay < MaxRetryDelay ? delay : MaxRetryDelay;
    }

    private async Task FollowAsync(HueBridgeAccount account, CancellationTokenSource running, Action connected)
    {
        var token = running.Token;
        using var client = new HueBridgeClient(account.Address, account.Key, account.Certificate);

        // Le flux d'abord : rien de ce qui change pendant la lecture de la maison n'est perdu.
        await using var events = await client.OpenEventsAsync(token).ConfigureAwait(false);
        var resources = await client.GetResourcesAsync(token).ConfigureAwait(false);
        lock (_gate)
        {
            if (_running != running)
            {
                return;
            }

            _home.Load(resources);
            _client = client;
        }

        connected();
        Report(running, "connected");
        try
        {
            await foreach (var batch in HueBridgeClient.ReadEventsAsync(events, token).ConfigureAwait(false))
            {
                lock (_gate)
                {
                    _home.Apply(batch);
                }

                Announce();
            }
        }
        finally
        {
            lock (_gate)
            {
                _client = _client == client ? null : _client;
            }
        }
    }

    /// <summary>La box a pu donner une autre adresse au pont : on le cherche par son identifiant, sur le réseau local seulement.</summary>
    private async Task FollowNewAddressAsync(HueBridgeAccount account, CancellationToken token)
    {
        try
        {
            var bridges = await _options.Find(false, token).ConfigureAwait(false);
            var found = bridges.FirstOrDefault(b => string.Equals(b.Id, account.Address.Id, StringComparison.OrdinalIgnoreCase));
            if (found is not null && found != account.Address)
            {
                Log.Info("[hue] le pont a changé d'adresse");
                _options.Save(account with { Address = found });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("[hue] recherche du pont impossible", ex);
        }
    }

    // ------------------------------------------------------------------ Commandes (faux si le pont n'est pas joignable ou refuse)

    /// <summary>
    /// Allume, éteint ou règle la luminosité d'une pièce. Des appels rapprochés (curseur qui glisse) sont regroupés : seules
    /// les dernières valeurs partent, au rythme que le pont accepte.
    /// </summary>
    public async Task<bool> SetRoomAsync(string roomId, bool? on, int? brightness)
    {
        string? group;
        RoomCommand? command;
        lock (_gate)
        {
            group = _home.LightGroup(roomId);
            if (group is null || _client is null)
            {
                return false;
            }

            if (!_commands.TryGetValue(group, out command))
            {
                _commands[group] = command = new RoomCommand();
            }

            // Régler la luminosité d'une pièce éteinte l'allume. Si une partie est allumée, le reste ne change pas.
            command.On = on ?? (brightness is not null && !_home.IsOn(group) ? true : command.On);
            command.Brightness = brightness ?? command.Brightness;
            if (command.Sending)
            {
                return true; // part avec le prochain envoi
            }

            command.Sending = true;
        }

        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (command.IsEmpty)
                    {
                        command.Sending = false; // dans le verrou : une nouvelle valeur relance un envoi
                        return true;
                    }
                }

                var wait = command.NextAt - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait).ConfigureAwait(false);
                }

                JsonObject change;
                lock (_gate)
                {
                    change = command.Take(); // avec les valeurs arrivées pendant l'attente
                }

                if (!await ChangeAsync("grouped_light", group, change, () => _home.Change(group, change)).ConfigureAwait(false))
                {
                    lock (_gate)
                    {
                        command.Take(); // ne part pas plus tard, hors de propos
                    }

                    return false;
                }

                command.NextAt = DateTime.UtcNow + _options.CommandInterval;
            }
        }
        finally
        {
            lock (_gate)
            {
                command.Sending = false;
            }
        }
    }

    /// <summary>Applique une scène à sa pièce.</summary>
    public Task<bool> RecallSceneAsync(string sceneId)
    {
        lock (_gate)
        {
            if (_home.RoomOfScene(sceneId) is null)
            {
                return Task.FromResult(false);
            }
        }

        return ChangeAsync("scene", sceneId, Parse(new { recall = new { action = "active" } }), () => _home.ActivateScene(sceneId));
    }

    /// <summary>Pièce d'une scène (null : scène inconnue).</summary>
    public string? RoomOfScene(string sceneId)
    {
        lock (_gate)
        {
            return _home.RoomOfScene(sceneId);
        }
    }

    /// <summary>Une synchronisation est-elle en cours, dans cette pièce ou (null) n'importe où ?</summary>
    public bool IsStreaming(string? roomId = null)
    {
        lock (_gate)
        {
            return _home.ActiveStreams(roomId).Count > 0;
        }
    }

    /// <summary>Arrête la synchronisation d'une pièce, quelle que soit l'application qui la mène.</summary>
    public async Task<bool> StopStreamsAsync(string roomId)
    {
        IReadOnlyList<string> streams;
        lock (_gate)
        {
            streams = _home.ActiveStreams(roomId);
        }

        var done = true;
        foreach (var stream in streams)
        {
            done &= await ChangeAsync("entertainment_configuration", stream, Parse(new { action = "stop" }), () => { }).ConfigureAwait(false);
        }

        return done;
    }

    /// <summary>Envoie une commande ; une fois acceptée, l'affiche sans attendre l'événement du pont (une seconde plus tard).</summary>
    private async Task<bool> ChangeAsync(string type, string id, JsonObject change, Action accepted)
    {
        HueBridgeClient? client;
        lock (_gate)
        {
            client = _client;
        }

        if (client is null)
        {
            return false;
        }

        try
        {
            await client.ChangeAsync(type, id, change, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or HueBridgeRefusedException or ObjectDisposedException or OperationCanceledException)
        {
            Log.Warn($"[hue] commande refusée par le pont ({type}) : {ex.Message}");
            return false;
        }

        lock (_gate)
        {
            accepted();
        }

        Announce();
        return true;
    }

    // ------------------------------------------------------------------ Annonces

    private void Report(CancellationTokenSource running, string status)
    {
        lock (_gate)
        {
            if (_running != running)
            {
                return;
            }

            if (_status != status)
            {
                Log.Info($"[hue] pont : {status}");
            }

            _status = status;
        }

        Announce();
    }

    private void ReportLink(CancellationTokenSource linking, string? status)
    {
        lock (_gate)
        {
            if (_linking != linking)
            {
                return;
            }

            _linkStatus = status;
        }

        Announce();
    }

    /// <summary>Prévient d'un changement ; un événement du pont sans effet visible (capteur, autre appareil) n'annonce rien.</summary>
    private void Announce()
    {
        var current = JsonSerializer.Serialize(Current);
        lock (_gate)
        {
            if (current == _announced)
            {
                return;
            }

            _announced = current;
        }

        Changed?.Invoke();
    }

    private static JsonObject Parse(object value) => JsonSerializer.SerializeToNode(value)!.AsObject();

    /// <summary>Commande d'une pièce en attente d'envoi.</summary>
    private sealed class RoomCommand
    {
        public bool? On { get; set; }

        public int? Brightness { get; set; }

        public bool Sending { get; set; }

        public DateTime NextAt { get; set; }

        public bool IsEmpty => On is null && Brightness is null;

        /// <summary>Retire ce qui reste à envoyer.</summary>
        public JsonObject Take()
        {
            var change = new JsonObject();
            if (On is { } on)
            {
                change["on"] = Parse(new { on });
            }

            if (Brightness is { } brightness && On != false)
            {
                change["dimming"] = Parse(new { brightness });
            }

            On = null;
            Brightness = null;
            return change;
        }
    }
}
