using Haayaa.Host.Widgets;

namespace Haayaa.Host.Services;

/// <summary>
/// Abonnements des widgets aux flux de l'hôte (« system », « media »). Un flux n'est actif
/// (collecte en cours) que tant qu'il a au moins un abonné. Thread UI uniquement.
/// </summary>
public sealed class SubscriptionHub
{
    private readonly Dictionary<WidgetHost, HashSet<string>> _subscriptions = new();

    /// <summary>Premier abonné d'un flux.</summary>
    public event Action<string>? TopicActivated;

    /// <summary>Plus aucun abonné pour un flux.</summary>
    public event Action<string>? TopicDeactivated;

    public bool Add(WidgetHost widget, string topic)
    {
        var wasActive = Count(topic) > 0;
        if (!_subscriptions.TryGetValue(widget, out var topics))
        {
            _subscriptions[widget] = topics = new HashSet<string>(StringComparer.Ordinal);
        }

        if (!topics.Add(topic))
        {
            return false;
        }

        if (!wasActive)
        {
            TopicActivated?.Invoke(topic);
        }

        return true;
    }

    public bool Remove(WidgetHost widget, string topic)
    {
        if (!_subscriptions.TryGetValue(widget, out var topics) || !topics.Remove(topic))
        {
            return false;
        }

        if (topics.Count == 0)
        {
            _subscriptions.Remove(widget);
        }

        if (Count(topic) == 0)
        {
            TopicDeactivated?.Invoke(topic);
        }

        return true;
    }

    /// <summary>Libère tous les abonnements d'un widget (page rechargée ou fermée).</summary>
    public void RemoveAll(WidgetHost widget)
    {
        if (!_subscriptions.Remove(widget, out var topics))
        {
            return;
        }

        foreach (var topic in topics)
        {
            if (Count(topic) == 0)
            {
                TopicDeactivated?.Invoke(topic);
            }
        }
    }

    public int Count(string topic) => _subscriptions.Values.Count(t => t.Contains(topic));

    public IReadOnlyList<WidgetHost> Subscribers(string topic) =>
        _subscriptions.Where(kv => kv.Value.Contains(topic)).Select(kv => kv.Key).ToList();
}
