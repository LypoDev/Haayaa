using Haayaa.Core.Hue;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Maison d'essai : un faux pont Hue et un faux Hue Sync qui se connaissent, comme les vrais.
/// (Fichier partagé avec tests/App.Core.Tests.)
/// </summary>
public sealed class HueTestHome : IDisposable
{
    private readonly Func<HueBridgeAccount?> _load;
    private readonly Action<HueBridgeAccount?> _save;

    /// <param name="load">Lit le pont retenu ; en mémoire par défaut.</param>
    /// <param name="save">Retient le pont ; en mémoire par défaut.</param>
    public HueTestHome(Func<HueBridgeAccount?>? load = null, Action<HueBridgeAccount?>? save = null)
    {
        HueBridgeAccount? account = null;
        _load = load ?? (() => account);
        _save = save ?? (value => account = value);
        HueSync.SyncingChanged += Bridge.SetStreaming;
    }

    public HueSyncSimulator HueSync { get; } = new HueSyncSimulator().Open();

    public HueBridgeSimulator Bridge { get; } = new HueBridgeSimulator().Open();

    /// <summary>Hue Sync, tel que Haayaa le trouve sur l'ordinateur.</summary>
    public HueSyncPresence Presence { get; set; } = HueSyncPresence.Running;

    /// <summary>Pont retenu par Haayaa (null : aucun).</summary>
    public HueBridgeAccount? Account => _load();

    /// <summary>Ponts visibles sur le réseau.</summary>
    public Func<IReadOnlyList<HueBridgeAddress>>? Visible { get; set; }

    /// <summary>Haayaa relié à cette maison. Le bouton du pont est « pressé » à la troisième demande, trois secondes plus tard.</summary>
    public HueController CreateController()
    {
        Bridge.PressAtRequest = 3;
        return CreateController(fast: false);
    }

    /// <param name="fast">Délais raccourcis, pour les tests unitaires.</param>
    /// <param name="commandInterval">Intervalle entre deux commandes, et entre deux demandes de clé.</param>
    public HueController CreateController(bool fast, TimeSpan? commandInterval = null) => new(
        new HueSyncLink(() => Presence, HueSync.Port, fast ? TimeSpan.FromMilliseconds(200) : null),
        new HueBridgeLink(new HueBridgeLinkOptions
        {
            Load = _load,
            Save = _save,
            Find = (_, _) => Task.FromResult(Visible?.Invoke() ?? new[] { Bridge.Address }),
            LinkTime = TimeSpan.FromSeconds(fast ? 1 : 60),
            RetryDelay = TimeSpan.FromMilliseconds(fast ? 50 : 2000),
            CommandInterval = commandInterval ?? TimeSpan.FromMilliseconds(fast ? 100 : 1000),
        }),
        fast ? TimeSpan.FromMilliseconds(20) : null);

    public void Dispose()
    {
        HueSync.Dispose();
        Bridge.Dispose();
    }
}
