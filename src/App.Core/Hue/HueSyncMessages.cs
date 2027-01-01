using System.Text.Json;

namespace Haayaa.Core.Hue;

/// <summary>Ce que fait Hue Sync.</summary>
public enum HueSyncActivity
{
    /// <summary>Hue Sync ne joint pas le pont Hue.</summary>
    NoBridge,

    /// <summary>Pont connecté, synchronisation arrêtée.</summary>
    Ready,

    /// <summary>Synchronisation des lumières en cours.</summary>
    Syncing,
}

/// <summary>État annoncé par Hue Sync.</summary>
/// <param name="Mode">video, games, music ou scenes (null : inconnu).</param>
/// <param name="Intensity">subtle, moderate, high ou extreme (null : sans objet, comme pour les scènes, ou inconnue).</param>
/// <param name="Brightness">Luminosité, de 0 à 100 (null : inconnue).</param>
public sealed record HueSyncState(HueSyncActivity Activity, string? Mode, string? Intensity, int? Brightness);

/// <summary>
/// Messages échangés avec Hue Sync par son option « Commande tierce ». Signify ne les documente pas : vocabulaire relevé
/// dans Hue Sync 1.13.1 et recoupé avec le projet HueGhost (voir docs/MAINTENANCE.md).
/// </summary>
public static class HueSyncMessages
{
    /// <summary>Port de Hue Sync (modifiable seulement dans son fichier de configuration).</summary>
    public const int DefaultPort = 24851;

    /// <summary>Modes de synchronisation. Hue Sync annonce aussi « scenes », qu'aucune commande ne permet de choisir.</summary>
    public static IReadOnlyList<string> SyncModes { get; } = new[] { "video", "games", "music" };

    /// <summary>Intensités, de la plus douce à la plus vive.</summary>
    public static IReadOnlyList<string> Intensities { get; } = new[] { "subtle", "moderate", "high", "extreme" };

    /// <summary>Lit un message d'état ; null s'il est illisible ou d'un autre type. Une valeur inconnue devient null.</summary>
    public static HueSyncState? ParseState(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "event") != "app_state_update" ||
                !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            HueSyncActivity? activity = Text(data, "state") switch
            {
                "bridge_disconnected" => HueSyncActivity.NoBridge,
                "bridge_connected" => HueSyncActivity.Ready,
                "syncing" => HueSyncActivity.Syncing,
                _ => null,
            };
            if (activity is null)
            {
                return null;
            }

            var mode = Text(data, "mode");
            var intensity = Text(data, "intensity");
            return new HueSyncState(
                activity.Value,
                mode is "scenes" || SyncModes.Contains(mode) ? mode : null,
                Intensities.Contains(intensity) ? intensity : null,
                data.TryGetProperty("bri", out var bri) && bri.ValueKind == JsonValueKind.Number
                    ? (int)Math.Round(Math.Clamp(bri.GetDouble(), 0, 100))
                    : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Démarre la synchronisation dans un mode ; l'intensité reste celle que Hue Sync a retenue pour ce mode.</summary>
    public static string StartSync(string mode) => JsonSerializer.Serialize(new { command = "start_sync", data = new { mode } });

    public static string StopSync() => JsonSerializer.Serialize(new { command = "stop_sync" });

    /// <summary>Change de mode. Ignoré par Hue Sync quand la synchronisation est arrêtée.</summary>
    public static string SetMode(string mode) => JsonSerializer.Serialize(new { command = "set_app_mode", data = new { mode } });

    /// <summary>Change l'intensité. Ignoré par Hue Sync quand la synchronisation est arrêtée.</summary>
    public static string SetIntensity(string intensity) =>
        JsonSerializer.Serialize(new { command = "set_intensity", data = new { intensity } });

    /// <summary>Augmente ou diminue la luminosité : Hue Sync n'accepte pas de valeur absolue.</summary>
    public static string ChangeBrightness(int step) => JsonSerializer.Serialize(new { command = "inc_bri", data = new { step } });

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
