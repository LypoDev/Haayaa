namespace Haayaa.Core.Hue;

/// <summary>État complet transmis aux widgets ; une partie est null tant qu'elle est inconnue.</summary>
/// <param name="Sync">L'application Hue Sync : synchronisation avec les jeux, la musique et la vidéo.</param>
/// <param name="Bridge">Le pont Hue : allumage, luminosité et scènes de chaque pièce.</param>
public sealed record HueState(HueSyncStatus? Sync, HueBridgeStatus? Bridge);

/// <summary>
/// Réunit Hue Sync et le pont Hue. Pendant une synchronisation, les lumières ignorent les autres commandes : éteindre ou
/// choisir une scène l'arrête d'abord.
/// </summary>
public sealed class HueController : IDisposable
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _releaseMargin;

    /// <param name="releaseMargin">Temps laissé aux lumières pour retrouver leur état après une synchronisation (0,7 s par défaut).</param>
    public HueController(HueSyncLink sync, HueBridgeLink bridge, TimeSpan? releaseMargin = null)
    {
        Sync = sync;
        Bridge = bridge;
        _releaseMargin = releaseMargin ?? TimeSpan.FromMilliseconds(700);
        Sync.Changed += _ => Changed?.Invoke();
        Bridge.Changed += () => Changed?.Invoke();
    }

    public HueSyncLink Sync { get; }

    public HueBridgeLink Bridge { get; }

    public HueState Current => new(Sync.Current, Bridge.Current);

    /// <summary>L'état a changé (fil du pool).</summary>
    public event Action? Changed;

    public void Start()
    {
        Sync.Start();
        Bridge.Start();
    }

    public void Stop()
    {
        Sync.Stop();
        Bridge.Stop();
    }

    /// <summary>Allume, éteint ou règle la luminosité d'une pièce. Faux si le pont n'est pas joignable ou refuse.</summary>
    public async Task<bool> SetLightsAsync(string roomId, bool? on, int? brightness)
    {
        if (on == false)
        {
            await ReleaseAsync(roomId).ConfigureAwait(false);
        }

        return await Bridge.SetRoomAsync(roomId, on, brightness).ConfigureAwait(false);
    }

    /// <summary>Applique une scène. Faux si elle est inconnue, ou si le pont n'est pas joignable ou refuse.</summary>
    public async Task<bool> RecallSceneAsync(string sceneId)
    {
        if (Bridge.RoomOfScene(sceneId) is not { } room)
        {
            return false;
        }

        await ReleaseAsync(room).ConfigureAwait(false);
        return await Bridge.RecallSceneAsync(sceneId).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Sync.Dispose();
        Bridge.Dispose();
    }

    /// <summary>Arrête la synchronisation de cette pièce, s'il y en a une, et attend que ses lumières soient libres.</summary>
    private async Task ReleaseAsync(string roomId)
    {
        var bySync = Sync.Current?.Status == "syncing";

        // Le pont n'annonce une synchronisation qu'au bout d'une seconde : juste après son début, on se fie à Hue Sync.
        if (!Bridge.IsStreaming(roomId) && (!bySync || Bridge.IsStreaming()))
        {
            return;
        }

        // Par Hue Sync si c'est lui, pour que sa fenêtre reste juste ; sinon (boîtier HDMI, téléviseur…) par le pont.
        if (!bySync || !await Sync.StopSyncAsync().ConfigureAwait(false))
        {
            await Bridge.StopStreamsAsync(roomId).ConfigureAwait(false);
        }

        for (var end = DateTime.UtcNow + ReleaseTimeout; Bridge.IsStreaming(roomId) && DateTime.UtcNow < end;)
        {
            await Task.Delay(50).ConfigureAwait(false);
        }

        await Task.Delay(_releaseMargin).ConfigureAwait(false);
    }
}
