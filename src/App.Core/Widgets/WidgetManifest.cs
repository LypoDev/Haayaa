using System.Text.Json.Serialization;

namespace Haayaa.Core.Widgets;

/// <summary>Taille en pixels indépendants (DIP = pixels CSS du widget).</summary>
public sealed class WidgetSize
{
    public WidgetSize()
    {
    }

    public WidgetSize(double width, double height)
    {
        Width = width;
        Height = height;
    }

    public double Width { get; set; }

    public double Height { get; set; }

    public override string ToString() => $"{Width}x{Height}";
}

/// <summary>
/// Contenu du fichier <c>manifest.json</c> d'un widget.
/// Voir docs/widget-guide.md pour la description complète du format.
/// </summary>
public sealed class WidgetManifest
{
    /// <summary>Identifiant unique (minuscules, chiffres, points, tirets), ex. « haayaa.clock ».</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Nom affiché.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Version (ex. « 1.2.0 »).</summary>
    public string Version { get; set; } = "1.0.0";

    public string? Author { get; set; }

    public string? Description { get; set; }

    /// <summary>Catégorie libre utilisée pour regrouper les widgets dans le panneau d'ajout.</summary>
    public string? Category { get; set; }

    /// <summary>Page d'entrée, relative au dossier du widget (index.html par défaut).</summary>
    public string Entry { get; set; } = "index.html";

    /// <summary>Icône (fichier relatif au dossier du widget, SVG ou PNG), facultative.</summary>
    public string? Icon { get; set; }

    /// <summary>Taille par défaut en DIP.</summary>
    public WidgetSize DefaultSize { get; set; } = new(300, 200);

    /// <summary>Taille minimale (facultative).</summary>
    public WidgetSize? MinSize { get; set; }

    /// <summary>Taille maximale (facultative).</summary>
    public WidgetSize? MaxSize { get; set; }

    /// <summary>Le widget peut-il être redimensionné en mode édition ?</summary>
    public bool Resizable { get; set; } = true;

    /// <summary>Permissions demandées (voir <see cref="Permissions.WidgetPermissions"/>).</summary>
    public List<string> Permissions { get; set; } = new();

    /// <summary>
    /// Restriction facultative des hôtes joignables avec la permission « network » (ex. « api.open-meteo.com »).
    /// Si absente, tous les hôtes HTTPS sont autorisés.
    /// </summary>
    public List<string>? NetworkHosts { get; set; }

    /// <summary>Version minimale de l'application requise (facultative).</summary>
    public string? MinAppVersion { get; set; }

    /// <summary>Taille minimale effective.</summary>
    [JsonIgnore]
    public WidgetSize EffectiveMinSize => MinSize ?? new WidgetSize(Math.Min(120, DefaultSize.Width), Math.Min(80, DefaultSize.Height));

    /// <summary>Taille maximale effective.</summary>
    [JsonIgnore]
    public WidgetSize EffectiveMaxSize => MaxSize ?? new WidgetSize(Math.Max(1600, DefaultSize.Width), Math.Max(1200, DefaultSize.Height));

    public bool Requests(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);
}
