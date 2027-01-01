using System.Text.Json.Nodes;

namespace Haayaa.Core.Hue;

/// <summary>Scène enregistrée dans l'application Philips Hue.</summary>
/// <param name="Colors">Quelques couleurs de la scène (« #rrggbb »), quatre au plus.</param>
public sealed record HueScene(string Id, string Name, bool Active, IReadOnlyList<string> Colors);

/// <summary>Pièce, zone, ou maison entière.</summary>
/// <param name="Lights">Nombre de lumières.</param>
/// <param name="On">Au moins une lumière est allumée.</param>
/// <param name="Brightness">Luminosité moyenne des lumières allumées, de 0 à 100.</param>
/// <param name="Syncing">Une synchronisation (Hue Sync ou autre) tient ces lumières : elles ignorent les autres commandes.</param>
public sealed record HueRoom(string Id, string Name, int Lights, bool On, int Brightness, bool Syncing, IReadOnlyList<HueScene> Scenes);

/// <summary>
/// Ce que le pont sait de la maison. Chargé en une fois, puis tenu à jour par les événements du pont, qui ne donnent que
/// les propriétés modifiées. Format : API v2 du pont (« CLIP »), https://developers.meethue.com.
/// </summary>
public sealed class HueHome
{
    private const int MaxColors = 4;

    private static readonly string[] s_groupTypes = { "room", "zone", "bridge_home" };
    private static readonly HashSet<string> s_types = new(StringComparer.Ordinal)
    {
        "room", "zone", "bridge_home", "light", "grouped_light", "scene", "entertainment_configuration",
    };

    private readonly Dictionary<string, JsonObject> _resources = new(StringComparer.Ordinal);

    /// <summary>Remplace tout par la liste complète des ressources du pont.</summary>
    public void Load(JsonArray resources)
    {
        _resources.Clear();
        foreach (var resource in resources.OfType<JsonObject>())
        {
            Store(resource);
        }
    }

    /// <summary>Applique un lot d'événements du pont.</summary>
    public void Apply(JsonArray events)
    {
        foreach (var e in events.OfType<JsonObject>())
        {
            foreach (var change in (e["data"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                switch (Text(e["type"]))
                {
                    case "update":
                        Change(Text(change["id"]), change);
                        break;
                    case "add":
                        Store(change);
                        break;
                    case "delete":
                        _resources.Remove(Text(change["id"]));
                        break;
                }
            }
        }
    }

    /// <summary>Modifie une ressource connue (événement, ou commande que le pont vient d'accepter).</summary>
    public void Change(string id, JsonObject change)
    {
        if (_resources.TryGetValue(id, out var resource))
        {
            Merge(resource, change);
        }
    }

    /// <summary>Retient l'effet d'une scène que le pont vient d'accepter : elle seule est active, la pièce est allumée.</summary>
    public void ActivateScene(string sceneId)
    {
        var room = RoomOfScene(sceneId);
        foreach (var scene in OfType("scene").Where(s => Target(s["group"]) == room))
        {
            Change(Text(scene["id"]), Status(Text(scene["id"]) == sceneId ? "static" : "inactive"));
        }

        if (room is not null && LightGroup(room) is { } group)
        {
            Change(group, new JsonObject { ["on"] = new JsonObject { ["on"] = true } });
        }

        static JsonObject Status(string active) => new() { ["status"] = new JsonObject { ["active"] = active } };
    }

    /// <summary>Pièces, puis zones, puis maison entière. En tête : celles que Hue Sync peut synchroniser.</summary>
    public IReadOnlyList<HueRoom> Describe()
    {
        var groups = s_groupTypes.SelectMany(OfType).Where(g => LightsOf(g).Count > 0 && LightGroup(Text(g["id"])) is not null).ToList();
        if (groups.Count(g => Text(g["type"]) != "bridge_home") == 1)
        {
            groups.RemoveAll(g => Text(g["type"]) == "bridge_home"); // une seule pièce : c'est toute la maison
        }

        var streams = OfType("entertainment_configuration").ToList();
        return groups
            .OrderByDescending(g => Text(g["type"]) != "bridge_home" && streams.Any(s => Shares(s, g)))
            .ThenBy(g => Array.IndexOf(s_groupTypes, Text(g["type"])))
            .ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase)
            .Select(g =>
            {
                var lightGroup = LightGroup(Text(g["id"]))!;
                return new HueRoom(
                    Text(g["id"]),
                    NameOf(g),
                    LightsOf(g).Count,
                    IsOn(lightGroup),
                    (int)Math.Round(Number(_resources.GetValueOrDefault(lightGroup)?["dimming"]?["brightness"]) ?? 0),
                    streams.Any(s => IsActive(s) && Shares(s, g)),
                    ScenesOf(Text(g["id"])));
            })
            .ToList();
    }

    /// <summary>Commande groupée des lumières d'une pièce (ressource « grouped_light »).</summary>
    public string? LightGroup(string roomId) =>
        _resources.GetValueOrDefault(roomId)?["services"] is JsonArray services
            ? services.Where(s => Text(s?["rtype"]) == "grouped_light").Select(Target).FirstOrDefault()
            : null;

    /// <summary>Au moins une lumière de ce groupe est-elle allumée ?</summary>
    public bool IsOn(string lightGroup) => _resources.GetValueOrDefault(lightGroup)?["on"]?["on"]?.GetValue<bool>() ?? false;

    public string? RoomOfScene(string sceneId) =>
        _resources.GetValueOrDefault(sceneId) is { } scene && Text(scene["type"]) == "scene" ? Target(scene["group"]) : null;

    /// <summary>Synchronisations en cours, toutes pièces confondues ou dans une seule.</summary>
    public IReadOnlyList<string> ActiveStreams(string? roomId = null) =>
        OfType("entertainment_configuration")
            .Where(s => IsActive(s) && (roomId is null || (_resources.GetValueOrDefault(roomId) is { } room && Shares(s, room))))
            .Select(s => Text(s["id"]))
            .ToList();

    private void Store(JsonObject resource)
    {
        if (s_types.Contains(Text(resource["type"])))
        {
            _resources[Text(resource["id"])] = (JsonObject)resource.DeepClone();
        }
    }

    private static void Merge(JsonObject target, JsonObject change)
    {
        foreach (var (name, value) in change)
        {
            if (value is JsonObject inner && target[name] is JsonObject known)
            {
                Merge(known, inner);
            }
            else
            {
                target[name] = value?.DeepClone();
            }
        }
    }

    private IEnumerable<JsonObject> OfType(string type) => _resources.Values.Where(r => Text(r["type"]) == type);

    /// <summary>Lumières d'un groupe : une pièce contient des appareils, une zone contient directement des lumières.</summary>
    private HashSet<string> LightsOf(JsonObject group)
    {
        var type = Text(group["type"]);
        var children = Targets(group["children"]);
        return OfType("light")
            .Where(l => type == "bridge_home" || children.Contains(type == "room" ? Target(l["owner"]) : Text(l["id"])))
            .Select(l => Text(l["id"]))
            .ToHashSet(StringComparer.Ordinal);
    }

    private bool Shares(JsonObject stream, JsonObject group)
    {
        var lights = Targets(stream["light_services"]);
        return lights.Count == 0 || lights.Overlaps(LightsOf(group)); // lumières non précisées : toutes, par prudence
    }

    private static bool IsActive(JsonObject stream) => Text(stream["status"]) == "active";

    private static string NameOf(JsonObject resource) =>
        Text(resource["type"]) == "bridge_home" ? "Toute la maison" : Text(resource["metadata"]?["name"]);

    private List<HueScene> ScenesOf(string roomId) => OfType("scene")
        .Where(s => Target(s["group"]) == roomId)
        .Select(s => new HueScene(Text(s["id"]), NameOf(s), Text(s["status"]?["active"]) is "static" or "dynamic_palette", ColorsOf(s)))
        .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private static List<string> ColorsOf(JsonObject scene)
    {
        // Palette de la scène, sinon ce qu'elle demande à chaque lumière.
        var palette = Items(scene["palette"]?["color"]).Concat(Items(scene["palette"]?["color_temperature"]));
        var actions = Items(scene["actions"]).Select(a => a["action"]).OfType<JsonObject>();
        return palette.Concat(actions).Select(ColorOf).OfType<string>().Distinct().Take(MaxColors).ToList();
    }

    private static string? ColorOf(JsonObject light) =>
        Number(light["color"]?["xy"]?["x"]) is { } x && Number(light["color"]?["xy"]?["y"]) is { } y ? HueColors.FromXy(x, y)
        : Number(light["color_temperature"]?["mirek"]) is { } mirek ? HueColors.FromMirek(mirek)
        : null;

    private static IEnumerable<JsonObject> Items(JsonNode? array) => (array as JsonArray ?? new JsonArray()).OfType<JsonObject>();

    private static HashSet<string> Targets(JsonNode? references) => Items(references).Select(Target).ToHashSet(StringComparer.Ordinal);

    private static string Target(JsonNode? reference) => Text(reference?["rid"]);

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;
}
