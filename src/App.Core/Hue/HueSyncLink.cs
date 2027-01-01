using Haayaa.Core.Diagnostics;

namespace Haayaa.Core.Hue;

/// <summary>Présence de l'application Hue Sync sur l'ordinateur.</summary>
public enum HueSyncPresence
{
    /// <summary>Pas installée.</summary>
    Missing,

    /// <summary>Installée, mais fermée.</summary>
    Closed,

    /// <summary>Lancée à l'instant : elle n'écoute pas encore forcément.</summary>
    Starting,

    Running,
}

/// <summary>État de Hue Sync transmis aux widgets.</summary>
/// <param name="Status">
/// missing (Hue Sync n'est pas installé), closed (fermé), starting (démarre), locked (option « Commande tierce »
/// désactivée), noBridge (pont injoignable), ready (synchronisation arrêtée) ou syncing (en cours).
/// </param>
public sealed record HueSyncStatus(string Status, string? Mode = null, string? Intensity = null, int? Brightness = null);

/// <summary>
/// Liaison avec Hue Sync, maintenue tant qu'un widget la regarde : repère l'application, s'y connecte, se reconnecte
/// quand elle redémarre et transmet les commandes. L'état est toujours celui que Hue Sync annonce.
/// </summary>
public sealed class HueSyncLink : IDisposable
{
    private readonly Func<HueSyncPresence> _presence;
    private readonly int _port;
    private readonly TimeSpan _retryDelay;
    private readonly object _gate = new();
    private CancellationTokenSource? _running;
    private HueSyncClient? _client;
    private HueSyncStatus? _current;
    private volatile string _lastMode = "video";

    /// <param name="presence">Cherche Hue Sync sur l'ordinateur.</param>
    /// <param name="port">Port de Hue Sync.</param>
    /// <param name="retryDelay">Délai entre deux essais tant que la liaison n'est pas établie (4 s par défaut).</param>
    public HueSyncLink(Func<HueSyncPresence> presence, int port = HueSyncMessages.DefaultPort, TimeSpan? retryDelay = null)
    {
        _presence = presence;
        _port = port;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(4);
    }

    /// <summary>L'état a changé (fil du pool).</summary>
    public event Action<HueSyncStatus>? Changed;

    /// <summary>État courant (null : liaison arrêtée, ou pas encore connu).</summary>
    public HueSyncStatus? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Premier widget : établit la liaison.</summary>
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

    /// <summary>Plus aucun widget : ferme la liaison (la synchronisation en cours continue).</summary>
    public void Stop()
    {
        CancellationTokenSource? running;
        lock (_gate)
        {
            running = _running;
            _running = null;
            _client = null;
            _current = null;
        }

        running?.Cancel();
    }

    /// <summary>
    /// Démarre la synchronisation, ou change de mode si elle est en cours ; sans mode, reprend le dernier utilisé.
    /// Comme les autres commandes, renvoie faux si Hue Sync n'est pas joignable ou ne suit pas.
    /// </summary>
    public Task<bool> StartSyncAsync(string? mode) => Connected?.StartAsync(mode ?? _lastMode) ?? Task.FromResult(false);

    public Task<bool> StopSyncAsync() => Connected?.StopAsync() ?? Task.FromResult(false);

    public Task<bool> SetIntensityAsync(string intensity) => Connected?.SetIntensityAsync(intensity) ?? Task.FromResult(false);

    public Task<bool> SetBrightnessAsync(int value) => Connected?.SetBrightnessAsync(value) ?? Task.FromResult(false);

    public void Dispose() => Stop();

    private HueSyncClient? Connected
    {
        get
        {
            lock (_gate)
            {
                return _client;
            }
        }
    }

    private async Task RunAsync(CancellationTokenSource running)
    {
        try
        {
            while (true)
            {
                var presence = _presence();
                var delay = _retryDelay;
                if (presence is HueSyncPresence.Starting or HueSyncPresence.Running)
                {
                    using var client = await HueSyncClient.ConnectAsync(_port, running.Token).ConfigureAwait(false);
                    if (client is not null)
                    {
                        await FollowAsync(client, running).ConfigureAwait(false);
                        await Task.Delay(_retryDelay / 4, running.Token).ConfigureAwait(false); // le temps que Hue Sync se ferme
                        continue;
                    }

                    presence = _presence(); // refusé : Hue Sync a pu se fermer pendant l'essai
                    delay = presence == HueSyncPresence.Starting ? _retryDelay / 4 : _retryDelay;
                }

                Report(running, Describe(presence));
                await Task.Delay(delay, running.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Plus aucun widget.
        }
        catch (Exception ex)
        {
            Log.Error("[hue] liaison avec Hue Sync interrompue", ex);
        }
    }

    private async Task FollowAsync(HueSyncClient client, CancellationTokenSource running)
    {
        client.StateChanged += state =>
        {
            if (state.Mode is { } mode && HueSyncMessages.SyncModes.Contains(mode))
            {
                _lastMode = mode;
            }

            Report(running, Describe(state));
        };
        SetClient(running, client);
        try
        {
            await client.ReceiveAsync(running.Token).ConfigureAwait(false);
        }
        finally
        {
            SetClient(running, null);
        }
    }

    private static HueSyncStatus Describe(HueSyncPresence presence) => new(presence switch
    {
        HueSyncPresence.Missing => "missing",
        HueSyncPresence.Closed => "closed",
        HueSyncPresence.Starting => "starting",
        _ => "locked", // ouvert, mais il n'écoute pas
    });

    private static HueSyncStatus Describe(HueSyncState state) => new(
        state.Activity switch
        {
            HueSyncActivity.Syncing => "syncing",
            HueSyncActivity.Ready => "ready",
            _ => "noBridge",
        },
        state.Mode,
        state.Intensity,
        state.Brightness);

    // Une liaison arrêtée (widget rechargé) peut finir après le début de la suivante : elle ne touche plus à rien.
    private void SetClient(CancellationTokenSource running, HueSyncClient? client)
    {
        lock (_gate)
        {
            if (_running == running)
            {
                _client = client;
            }
        }
    }

    private void Report(CancellationTokenSource running, HueSyncStatus status)
    {
        string? previous;
        lock (_gate)
        {
            if (_running != running || _current == status)
            {
                return;
            }

            previous = _current?.Status;
            _current = status;
        }

        if (previous != status.Status)
        {
            Log.Info($"[hue] Hue Sync : {status.Status}");
        }

        Changed?.Invoke(status);
    }
}
