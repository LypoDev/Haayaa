using System.Text.Json;
using System.Text.Json.Nodes;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;

namespace Haayaa.Core.Bridge;

/// <summary>Codes d'erreur renvoyés aux widgets.</summary>
public static class BridgeErrors
{
    public const string PermissionDenied = "permission_denied";
    public const string MethodNotFound = "method_not_found";
    public const string InvalidParams = "invalid_params";
    public const string InvalidRequest = "invalid_request";
    public const string QuotaExceeded = "quota_exceeded";
    public const string Unavailable = "unavailable";
    public const string RateLimited = "rate_limited";
    public const string Internal = "internal_error";
}

/// <summary>Erreur « métier » renvoyée au widget (code + message).</summary>
public sealed class BridgeException : Exception
{
    public BridgeException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Contexte d'un appel : l'instance de widget appelante et ses permissions effectives.</summary>
public interface IBridgeContext
{
    string InstanceId { get; }

    string WidgetId { get; }

    /// <summary>Vrai si la permission est demandée par le manifest ET accordée par l'utilisateur.</summary>
    bool HasPermission(string permission);

    /// <summary>Envoie un événement au widget.</summary>
    void PostEvent(string name, object? data);
}

/// <summary>Gestionnaire d'une méthode de l'API.</summary>
public delegate Task<object?> BridgeHandler(IBridgeContext context, JsonElement parameters);

/// <summary>
/// Routeur de l'API <c>window.app</c>. Chaque méthode est associée (ou non) à une permission ;
/// la vérification est faite ici, côté hôte, pour chaque appel : c'est la seule barrière qui compte,
/// le code JavaScript du widget n'étant pas digne de confiance.
/// </summary>
public sealed class BridgeRouter
{
    private readonly Dictionary<string, (string? Permission, BridgeHandler Handler)> _routes = new(StringComparer.Ordinal);

    /// <summary>Un appel a été refusé faute de permission (journalisation, statistiques).</summary>
    public event Action<IBridgeContext, string, string>? PermissionDenied;

    /// <summary>Enregistre une méthode. <paramref name="permission"/> null = méthode accessible à tous les widgets.</summary>
    public void Register(string method, string? permission, BridgeHandler handler)
    {
        _routes[method] = (permission, handler);
    }

    public IReadOnlyCollection<string> Methods => _routes.Keys;

    /// <summary>Permission requise par une méthode (null si aucune ou méthode inconnue).</summary>
    public string? RequiredPermission(string method) => _routes.TryGetValue(method, out var r) ? r.Permission : null;

    /// <summary>
    /// Traite un message JSON <c>{ "id": n, "method": "...", "params": ... }</c> et renvoie la réponse JSON
    /// <c>{ "id": n, "result": ... }</c> ou <c>{ "id": n, "error": { "code", "message" } }</c>.
    /// Renvoie null si le message n'est pas une requête (pas d'identifiant).
    /// </summary>
    public async Task<string?> HandleAsync(IBridgeContext context, string json)
    {
        long? id = null;
        string method = string.Empty;
        JsonElement parameters;

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var idValue))
            {
                id = idValue;
            }

            if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            {
                return id is null ? null : Error(id.Value, BridgeErrors.InvalidRequest, "Champ « method » manquant.");
            }

            method = methodEl.GetString() ?? string.Empty;
            parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
        }
        catch (JsonException)
        {
            return null;
        }

        if (!_routes.TryGetValue(method, out var route))
        {
            return id is null ? null : Error(id.Value, BridgeErrors.MethodNotFound, $"Méthode inconnue : {method}");
        }

        if (route.Permission is not null && !context.HasPermission(route.Permission))
        {
            Log.Info($"[api] {context.WidgetId}/{context.InstanceId} : appel « {method} » refusé (permission « {route.Permission} » absente)");
            PermissionDenied?.Invoke(context, method, route.Permission);
            return id is null
                ? null
                : Error(id.Value, BridgeErrors.PermissionDenied, $"Permission « {route.Permission} » non accordée à ce widget.");
        }

        try
        {
            var result = await route.Handler(context, parameters).ConfigureAwait(true);
            return id is null ? null : Result(id.Value, result);
        }
        catch (BridgeException ex)
        {
            return id is null ? null : Error(id.Value, ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error($"[api] erreur dans « {method} » ({context.WidgetId})", ex);
            return id is null ? null : Error(id.Value, BridgeErrors.Internal, "Erreur interne de l'hôte.");
        }
    }

    /// <summary>Sérialise un événement envoyé au widget.</summary>
    public static string EventMessage(string name, object? data)
    {
        var node = new JsonObject
        {
            ["event"] = name,
            ["data"] = ToNode(data),
        };
        return node.ToJsonString(JsonDefaults.Messages);
    }

    private static string Result(long id, object? result)
    {
        var node = new JsonObject
        {
            ["id"] = id,
            ["result"] = ToNode(result),
        };
        return node.ToJsonString(JsonDefaults.Messages);
    }

    private static string Error(long id, string code, string message)
    {
        var node = new JsonObject
        {
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        };
        return node.ToJsonString(JsonDefaults.Messages);
    }

    private static JsonNode? ToNode(object? value)
    {
        return value switch
        {
            null => null,
            JsonNode n => n.DeepClone(),
            JsonElement e => e.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(e.GetRawText()),
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), JsonDefaults.Messages),
        };
    }

    // ------------------------------------------------------------------ Aides pour lire les paramètres

    public static string RequireString(JsonElement p, string name, int maxLength = 4096)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString() ?? string.Empty;
            if (s.Length > maxLength)
            {
                throw new BridgeException(BridgeErrors.InvalidParams, $"« {name} » est trop long ({maxLength} caractères maximum).");
            }

            return s;
        }

        throw new BridgeException(BridgeErrors.InvalidParams, $"Paramètre « {name} » (texte) obligatoire.");
    }

    public static string? OptionalString(JsonElement p, string name, int maxLength = 4096)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            return s is not null && s.Length > maxLength ? s[..maxLength] : s;
        }

        return null;
    }

    public static double? OptionalNumber(JsonElement p, string name)
    {
        return p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble()
            : null;
    }

    public static bool TryGetProperty(JsonElement p, string name, out JsonElement value)
    {
        value = default;
        return p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out value);
    }
}
