using System.Windows.Threading;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;

namespace Haayaa.Host.Services;

/// <summary>
/// Notifications Windows demandées par les widgets (permission « notifications ») : affichage immédiat
/// (limité en fréquence) et notifications programmées gérées par l'hôte — elles restent fiables même si
/// la page du widget est mise en veille par le navigateur.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);
    private const int MaxScheduledPerInstance = 50;

    private readonly TrayIcon _tray;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DateTime> _lastShown = new(StringComparer.Ordinal);
    private readonly List<Scheduled> _scheduled = new();

    private sealed record Scheduled(string InstanceId, string Id, DateTimeOffset At, string Title, string Body);

    public NotificationService(TrayIcon tray)
    {
        _tray = tray;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => FireDue();
    }

    /// <summary>Affiche une notification. Renvoie false si elle a été ignorée (trop fréquente).</summary>
    public bool Show(string instanceId, string title, string body)
    {
        var now = DateTime.UtcNow;
        if (_lastShown.TryGetValue(instanceId, out var last) && now - last < MinInterval)
        {
            throw new BridgeException(BridgeErrors.RateLimited, "Trop de notifications : patientez quelques secondes.");
        }

        _lastShown[instanceId] = now;
        Log.Info($"[notification] {instanceId} : {title}");
        return _tray.ShowNotification(Clean(title, 63), Clean(body, 255));
    }

    /// <summary>Programme une notification ; renvoie son identifiant.</summary>
    public string Schedule(string instanceId, string? id, DateTimeOffset at, string title, string body)
    {
        id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N")[..8] : id.Trim();
        _scheduled.RemoveAll(s => s.InstanceId == instanceId && s.Id == id);
        if (_scheduled.Count(s => s.InstanceId == instanceId) >= MaxScheduledPerInstance)
        {
            throw new BridgeException(BridgeErrors.QuotaExceeded, $"{MaxScheduledPerInstance} notifications programmées au maximum.");
        }

        _scheduled.Add(new Scheduled(instanceId, id, at, Clean(title, 63), Clean(body, 255)));
        _timer.Start();
        return id;
    }

    public bool Cancel(string instanceId, string id) => _scheduled.RemoveAll(s => s.InstanceId == instanceId && s.Id == id) > 0;

    /// <summary>Annule tout ce qu'une instance a programmé (widget retiré).</summary>
    public void CancelAll(string instanceId) => _scheduled.RemoveAll(s => s.InstanceId == instanceId);

    private void FireDue()
    {
        var now = DateTimeOffset.Now;
        var due = _scheduled.Where(s => s.At <= now).ToList();
        foreach (var s in due)
        {
            _scheduled.Remove(s);
            try
            {
                Log.Info($"[notification] programmée ({s.InstanceId}/{s.Id}) : {s.Title}");
                _tray.ShowNotification(s.Title, s.Body);
            }
            catch (Exception ex)
            {
                Log.Warn("[notification] affichage impossible", ex);
            }
        }

        if (_scheduled.Count == 0)
        {
            _timer.Stop();
        }
    }

    private static string Clean(string text, int max)
    {
        text = (text ?? string.Empty).Replace('\0', ' ').Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    public void Dispose()
    {
        _timer.Stop();
        _scheduled.Clear();
    }
}
