namespace Haayaa.Core.Launcher;

/// <summary>
/// Accueil du lanceur d'applications : applications épinglées et groupes nommés, modifiables par l'utilisateur.
/// Les applications sont désignées par leur identifiant dans le dossier « Applications » de Windows
/// (AUMID d'une application du Store, chemin d'un programme…), qui ne change pas d'une session à l'autre.
/// </summary>
public sealed class LauncherLayout
{
    public const int CurrentVersion = 1;

    /// <summary>Longueur maximale du nom d'un groupe.</summary>
    public const int MaxNameLength = 40;

    public const string DefaultGroupName = "Nouveau groupe";

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Applications épinglées en tête de l'accueil, dans l'ordre.</summary>
    public List<string> Pinned { get; set; } = new();

    /// <summary>Groupes d'applications, dans l'ordre d'affichage.</summary>
    public List<LauncherGroup> Groups { get; set; } = new();

    public bool IsPinned(string appId) => IndexOf(Pinned, appId) >= 0;

    /// <summary>Épingle une application (à la fin, ou à la position donnée). Faux si elle l'était déjà.</summary>
    public bool Pin(string appId, int? index = null)
    {
        if (string.IsNullOrWhiteSpace(appId) || IsPinned(appId))
        {
            return false;
        }

        Pinned.Insert(Math.Clamp(index ?? Pinned.Count, 0, Pinned.Count), appId);
        return true;
    }

    public bool Unpin(string appId)
    {
        var i = IndexOf(Pinned, appId);
        if (i < 0)
        {
            return false;
        }

        Pinned.RemoveAt(i);
        return true;
    }

    /// <summary>Déplace une application épinglée (position comptée sans elle).</summary>
    public bool MovePinned(string appId, int index) => Move(Pinned, appId, index);

    public LauncherGroup? FindGroup(string groupId) => Groups.FirstOrDefault(g => g.Id == groupId);

    /// <summary>Crée un groupe (à la fin) et le renvoie.</summary>
    public LauncherGroup AddGroup(string? name, IEnumerable<string>? apps = null)
    {
        var group = new LauncherGroup { Id = NewGroupId(), Name = CleanName(name, DefaultGroupName) };
        foreach (var app in apps ?? Enumerable.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(app) && IndexOf(group.Apps, app) < 0)
            {
                group.Apps.Add(app);
            }
        }

        Groups.Add(group);
        return group;
    }

    /// <summary>Renomme un groupe ; un nom vide est refusé.</summary>
    public bool RenameGroup(string groupId, string? name)
    {
        var group = FindGroup(groupId);
        var clean = CleanName(name, string.Empty);
        if (group is null || clean.Length == 0 || clean == group.Name)
        {
            return false;
        }

        group.Name = clean;
        return true;
    }

    public bool RemoveGroup(string groupId) => Groups.RemoveAll(g => g.Id == groupId) > 0;

    public bool MoveGroup(string groupId, int index)
    {
        var i = Groups.FindIndex(g => g.Id == groupId);
        if (i < 0)
        {
            return false;
        }

        var group = Groups[i];
        Groups.RemoveAt(i);
        Groups.Insert(Math.Clamp(index, 0, Groups.Count), group);
        return i != Groups.IndexOf(group);
    }

    /// <summary>Ajoute une application à un groupe (à la fin, ou à la position donnée).</summary>
    public bool AddToGroup(string groupId, string appId, int? index = null)
    {
        var group = FindGroup(groupId);
        if (group is null || string.IsNullOrWhiteSpace(appId) || IndexOf(group.Apps, appId) >= 0)
        {
            return false;
        }

        group.Apps.Insert(Math.Clamp(index ?? group.Apps.Count, 0, group.Apps.Count), appId);
        return true;
    }

    public bool RemoveFromGroup(string groupId, string appId)
    {
        var group = FindGroup(groupId);
        var i = group is null ? -1 : IndexOf(group.Apps, appId);
        if (i < 0)
        {
            return false;
        }

        group!.Apps.RemoveAt(i);
        return true;
    }

    public bool MoveInGroup(string groupId, string appId, int index) =>
        FindGroup(groupId) is { } group && Move(group.Apps, appId, index);

    /// <summary>
    /// Glisser-déposer dans l'accueil : déplace une application dans sa section ou vers une autre
    /// (groupe <c>null</c> = épinglées). <paramref name="index"/> est la position d'insertion telle qu'affichée,
    /// l'application déplacée encore à sa place.
    /// </summary>
    public bool MoveApp(string appId, string? fromGroupId, string? toGroupId, int index)
    {
        if (fromGroupId == toGroupId)
        {
            var list = toGroupId is null ? Pinned : FindGroup(toGroupId)?.Apps;
            var from = list is null ? -1 : IndexOf(list, appId);
            if (from < 0)
            {
                return false;
            }

            // Position comptée sans l'élément déplacé.
            return Move(list!, appId, from < index ? index - 1 : index);
        }

        var target = toGroupId is null ? Pinned : FindGroup(toGroupId)?.Apps;
        if (target is null)
        {
            return false;
        }

        var removed = fromGroupId is null ? Unpin(appId) : RemoveFromGroup(fromGroupId, appId);
        var added = toGroupId is null ? Pin(appId, index) : AddToGroup(toGroupId, appId, index);
        return removed || added;
    }

    /// <summary>Retire une application de l'accueil (épingles et groupes). Renvoie le nombre d'emplacements libérés.</summary>
    public int RemoveEverywhere(string appId)
    {
        var count = Unpin(appId) ? 1 : 0;
        foreach (var group in Groups)
        {
            var i = IndexOf(group.Apps, appId);
            if (i >= 0)
            {
                group.Apps.RemoveAt(i);
                count++;
            }
        }

        return count;
    }

    /// <summary>Corrige un fichier modifié à la main : doublons, identifiants vides, noms trop longs.</summary>
    public void Normalize()
    {
        Version = CurrentVersion;
        Pinned = Distinct(Pinned);
        Groups ??= new List<LauncherGroup>();
        Groups.RemoveAll(g => g is null);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            if (string.IsNullOrWhiteSpace(group.Id) || !ids.Add(group.Id))
            {
                group.Id = NewGroupId();
                ids.Add(group.Id);
            }

            group.Name = CleanName(group.Name, DefaultGroupName);
            group.Apps = Distinct(group.Apps);
        }
    }

    /// <summary>Nom nettoyé : espaces superflus retirés, longueur limitée (<paramref name="fallback"/> si vide).</summary>
    public static string CleanName(string? name, string fallback)
    {
        var clean = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > MaxNameLength)
        {
            clean = clean[..MaxNameLength].TrimEnd();
        }

        return clean.Length == 0 ? fallback : clean;
    }

    private string NewGroupId()
    {
        string id;
        do
        {
            id = Guid.NewGuid().ToString("N")[..10];
        }
        while (Groups.Any(g => g.Id == id));

        return id;
    }

    private static int IndexOf(List<string> list, string appId) =>
        list.FindIndex(a => string.Equals(a, appId, StringComparison.OrdinalIgnoreCase));

    private static bool Move(List<string> list, string appId, int index)
    {
        var i = IndexOf(list, appId);
        if (i < 0)
        {
            return false;
        }

        var item = list[i];
        list.RemoveAt(i);
        var target = Math.Clamp(index, 0, list.Count);
        list.Insert(target, item);
        return target != i;
    }

    private static List<string> Distinct(List<string>? list) =>
        (list ?? new List<string>())
        .Where(a => !string.IsNullOrWhiteSpace(a))
        .Select(a => a.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}

/// <summary>Groupe d'applications de l'accueil du lanceur.</summary>
public sealed class LauncherGroup
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = LauncherLayout.DefaultGroupName;

    public List<string> Apps { get; set; } = new();
}
