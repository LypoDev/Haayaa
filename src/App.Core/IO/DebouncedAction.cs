namespace Haayaa.Core.IO;

/// <summary>
/// Exécute une action après un délai d'inactivité : plusieurs déclenchements rapprochés
/// donnent une seule exécution (enregistrements groupés). L'action s'exécute sur un thread du pool.
/// </summary>
public sealed class DebouncedAction : IDisposable
{
    private readonly TimeSpan _delay;
    private readonly Action _action;
    private readonly Timer _timer;
    private readonly object _lock = new();
    private bool _pending;
    private bool _disposed;

    public DebouncedAction(TimeSpan delay, Action action)
    {
        _delay = delay;
        _action = action;
        _timer = new Timer(_ => Run(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Trigger()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _pending = true;
            _timer.Change(_delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Exécute immédiatement l'action si un déclenchement est en attente.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        Run();
    }

    private void Run()
    {
        lock (_lock)
        {
            if (!_pending)
            {
                return;
            }

            _pending = false;
        }

        _action();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}
