using Haayaa.Core.Settings;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Permissions;

/// <summary>
/// Décisions de l'utilisateur sur les permissions des widgets (enregistrées dans settings.json).
/// Une permission n'est effective que si elle est demandée par le manifest ET accordée ici.
/// </summary>
public sealed class PermissionService
{
    private readonly SettingsStore _settings;

    public PermissionService(SettingsStore settings)
    {
        _settings = settings;
    }

    /// <summary>Les décisions d'un widget ont changé (identifiant du widget).</summary>
    public event Action<string>? Changed;

    /// <summary>Décision enregistrée : true (accordée), false (refusée), null (jamais demandée).</summary>
    public bool? GetDecision(string widgetId, string permission)
    {
        var all = _settings.Current.Permissions;
        return all.TryGetValue(widgetId, out var map) && map.TryGetValue(permission, out var granted) ? granted : null;
    }

    public bool IsGranted(string widgetId, string permission) => GetDecision(widgetId, permission) == true;

    /// <summary>Le widget a déjà fait l'objet d'une décision (installation validée).</summary>
    public bool HasDecisions(string widgetId) => _settings.Current.Permissions.ContainsKey(widgetId);

    /// <summary>Permissions demandées par le widget, avec leur état actuel.</summary>
    public IReadOnlyList<(PermissionInfo Info, bool Granted)> Describe(WidgetManifest manifest) =>
        manifest.Permissions
            .Where(WidgetPermissions.IsKnown)
            .Distinct(StringComparer.Ordinal)
            .Select(p => (WidgetPermissions.Describe(p), IsGranted(manifest.Id, p)))
            .ToList();

    /// <summary>Enregistre les décisions (remplace celles du widget).</summary>
    public void SetDecisions(string widgetId, IReadOnlyDictionary<string, bool> decisions)
    {
        var before = Snapshot(widgetId);
        _settings.Update(s =>
        {
            s.Permissions[widgetId] = decisions
                .Where(d => WidgetPermissions.IsKnown(d.Key))
                .ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
        });

        if (!SameDecisions(before, Snapshot(widgetId)))
        {
            Changed?.Invoke(widgetId);
        }
    }

    public void Set(string widgetId, string permission, bool granted)
    {
        if (GetDecision(widgetId, permission) == granted)
        {
            return;
        }

        _settings.Update(s =>
        {
            if (!s.Permissions.TryGetValue(widgetId, out var map))
            {
                s.Permissions[widgetId] = map = new Dictionary<string, bool>(StringComparer.Ordinal);
            }

            map[permission] = granted;
        });
        Changed?.Invoke(widgetId);
    }

    /// <summary>Oublie les décisions (désinstallation).</summary>
    public void Forget(string widgetId)
    {
        if (!HasDecisions(widgetId))
        {
            return;
        }

        _settings.Update(s => s.Permissions.Remove(widgetId));
        Changed?.Invoke(widgetId);
    }

    /// <summary>
    /// Widgets intégrés (livrés avec l'application, donc de confiance) : leurs permissions sont accordées
    /// automatiquement la première fois ; l'utilisateur peut ensuite les retirer dans les réglages.
    /// Renvoie true si de nouvelles décisions ont été enregistrées.
    /// </summary>
    public bool EnsureBuiltInDefaults(WidgetPackage package)
    {
        if (!package.IsBuiltIn)
        {
            return false;
        }

        var missing = package.Manifest.Permissions
            .Where(p => WidgetPermissions.IsKnown(p) && GetDecision(package.Id, p) is null)
            .ToList();
        if (missing.Count == 0)
        {
            return false;
        }

        _settings.Update(s =>
        {
            if (!s.Permissions.TryGetValue(package.Id, out var map))
            {
                s.Permissions[package.Id] = map = new Dictionary<string, bool>(StringComparer.Ordinal);
            }

            foreach (var p in missing)
            {
                map[p] = true;
            }
        });
        return true;
    }

    private Dictionary<string, bool> Snapshot(string widgetId) =>
        _settings.Current.Permissions.TryGetValue(widgetId, out var map)
            ? new Dictionary<string, bool>(map, StringComparer.Ordinal)
            : new Dictionary<string, bool>(StringComparer.Ordinal);

    private static bool SameDecisions(Dictionary<string, bool> a, Dictionary<string, bool> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
}
