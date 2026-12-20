using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Haayaa.Core.IO;

/// <summary>Options de sérialisation JSON partagées (camelCase, énumérations en texte, commentaires tolérés).</summary>
public static class JsonDefaults
{
    /// <summary>Options pour les fichiers (indentés).</summary>
    public static readonly JsonSerializerOptions Files = Create(indented: true);

    /// <summary>Options pour les messages échangés avec les widgets (compact).</summary>
    public static readonly JsonSerializerOptions Messages = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // Résolveur explicite : nécessaire pour sérialiser des JsonNode contenant des valeurs .NET.
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
