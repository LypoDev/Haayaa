using System.Net.WebSockets;
using System.Text;

namespace Haayaa.Core.Hue;

/// <summary>
/// Une connexion à Hue Sync : WebSocket sur l'ordinateur lui-même, sans mot de passe. Hue Sync annonce son état à la
/// connexion puis après chaque changement ; il ne répond rien à une commande qu'il ignore, d'où les délais d'attente.
/// </summary>
public sealed class HueSyncClient : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private const int MaxBrightnessTries = 3;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan BrightnessTimeout = TimeSpan.FromMilliseconds(600);

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly object _gate = new();
    private readonly List<Waiter> _waiters = new();
    private HueSyncState? _state;
    private int _wantedBrightness;
    private bool _adjustingBrightness;

    private HueSyncClient()
    {
        _socket.Options.Proxy = null; // adresse locale : jamais par le proxy de Windows
    }

    /// <summary>L'état a changé (fil du pool).</summary>
    public event Action<HueSyncState>? StateChanged;

    /// <summary>Dernier état annoncé (null tant que Hue Sync n'a rien envoyé).</summary>
    public HueSyncState? State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    private bool IsSyncing => State is { Activity: HueSyncActivity.Syncing };

    /// <summary>Se connecte à Hue Sync ; null s'il n'écoute pas (option « Commande tierce » désactivée).</summary>
    public static async Task<HueSyncClient?> ConnectAsync(int port, CancellationToken token)
    {
        var client = new HueSyncClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(ConnectTimeout);
        try
        {
            await client._socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), limit.Token).ConfigureAwait(false);
            return client;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            client.Dispose();
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Reçoit les états jusqu'à la fermeture de la connexion (Hue Sync quitté, option désactivée).</summary>
    public async Task ReceiveAsync(CancellationToken token)
    {
        var buffer = new byte[MaxMessageBytes];
        var length = 0;
        try
        {
            while (length < buffer.Length)
            {
                var part = await _socket.ReceiveAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                length += part.Count;
                if (!part.EndOfMessage)
                {
                    continue;
                }

                if (part.MessageType == WebSocketMessageType.Text &&
                    HueSyncMessages.ParseState(Encoding.UTF8.GetString(buffer, 0, length)) is { } state)
                {
                    OnState(state);
                }

                length = 0;
            }
        }
        catch (WebSocketException)
        {
            // Hue Sync s'est fermé.
        }
        finally
        {
            Waiter[] abandoned;
            lock (_gate)
            {
                abandoned = _waiters.ToArray();
            }

            foreach (var waiter in abandoned)
            {
                waiter.Confirmed.TrySetCanceled(CancellationToken.None); // plus aucune réponse ne viendra
            }
        }
    }

    /// <summary>Démarre la synchronisation dans ce mode, ou change de mode si elle est en cours. Faux si Hue Sync ne suit pas.</summary>
    public async Task<bool> StartAsync(string mode)
    {
        if (!IsSyncing &&
            !await SendAsync(HueSyncMessages.StartSync(mode), s => s.Activity == HueSyncActivity.Syncing, StartTimeout).ConfigureAwait(false))
        {
            return false;
        }

        // La réponse au démarrage annonce encore le mode précédent : on redemande le mode voulu, sans effet s'il y est déjà.
        return State?.Mode == mode ||
               await SendAsync(HueSyncMessages.SetMode(mode), s => s.Mode == mode, AnswerTimeout).ConfigureAwait(false);
    }

    /// <summary>Arrête la synchronisation. Faux si Hue Sync ne suit pas.</summary>
    public async Task<bool> StopAsync() =>
        !IsSyncing || await SendAsync(HueSyncMessages.StopSync(), s => s.Activity != HueSyncActivity.Syncing, AnswerTimeout).ConfigureAwait(false);

    /// <summary>Change l'intensité du mode en cours. Faux si la synchronisation est arrêtée ou si Hue Sync ne suit pas.</summary>
    public async Task<bool> SetIntensityAsync(string intensity) =>
        IsSyncing && (State?.Intensity == intensity ||
                      await SendAsync(HueSyncMessages.SetIntensity(intensity), s => s.Intensity == intensity, AnswerTimeout).ConfigureAwait(false));

    /// <summary>
    /// Règle la luminosité. Hue Sync n'accepte que des écarts (« +5 ») : chacun est calculé sur le dernier état reçu et le
    /// suivant attend la réponse, sinon ils s'additionneraient. Pendant qu'un curseur glisse, les valeurs intermédiaires
    /// sont donc sautées et seule la dernière est atteinte.
    /// </summary>
    public async Task<bool> SetBrightnessAsync(int value)
    {
        lock (_gate)
        {
            _wantedBrightness = Math.Clamp(value, 0, 100);
            if (_adjustingBrightness)
            {
                return true; // le réglage en cours ira jusqu'à cette valeur
            }

            _adjustingBrightness = true;
        }

        try
        {
            var target = -1;
            var tries = 0;
            while (true)
            {
                int step;
                lock (_gate)
                {
                    if (_wantedBrightness != target)
                    {
                        target = _wantedBrightness;
                        tries = 0;
                    }

                    if (_state?.Brightness is not { } current || current == target || tries++ == MaxBrightnessTries)
                    {
                        _adjustingBrightness = false; // dans le verrou : une nouvelle valeur relance un réglage
                        return _state?.Brightness == target;
                    }

                    step = target - current;
                }

                await SendAsync(HueSyncMessages.ChangeBrightness(step), s => s.Brightness == target, BrightnessTimeout).ConfigureAwait(false);
            }
        }
        catch
        {
            lock (_gate)
            {
                _adjustingBrightness = false;
            }

            throw;
        }
    }

    /// <summary>Envoie une commande et attend l'état qui la confirme. Faux si le délai passe ou si la connexion est perdue.</summary>
    private async Task<bool> SendAsync(string message, Func<HueSyncState, bool> confirms, TimeSpan timeout)
    {
        var waiter = new Waiter(confirms);
        lock (_gate)
        {
            _waiters.Add(waiter);
        }

        try
        {
            await _sending.WaitAsync().ConfigureAwait(false);
            try
            {
                await _socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _sending.Release();
            }

            await waiter.Confirmed.Task.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or WebSocketException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            lock (_gate)
            {
                _waiters.Remove(waiter);
            }
        }
    }

    private void OnState(HueSyncState state)
    {
        bool changed;
        List<Waiter> confirmed;
        lock (_gate)
        {
            changed = state != _state;
            _state = state;
            confirmed = _waiters.Where(w => w.Confirms(state)).ToList();
        }

        if (changed)
        {
            StateChanged?.Invoke(state);
        }

        // En dernier : quand une commande se termine, l'état qui la confirme est déjà annoncé.
        foreach (var waiter in confirmed)
        {
            waiter.Confirmed.TrySetResult();
        }
    }

    public void Dispose() => _socket.Dispose();

    private sealed record Waiter(Func<HueSyncState, bool> Confirms)
    {
        public TaskCompletionSource Confirmed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
