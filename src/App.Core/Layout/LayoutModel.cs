namespace Haayaa.Core.Layout;

/// <summary>Rectangle en pixels indépendants (DIP), relatif au coin supérieur gauche du moniteur.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool Intersects(RectD o) => o.X < Right && o.Right > X && o.Y < Bottom && o.Bottom > Y;

    public override string ToString() => $"[{X:0.#},{Y:0.#} {Width:0.#}x{Height:0.#}]";
}

/// <summary>Contenu de layout.json : la disposition des widgets, par moniteur.</summary>
public sealed class LayoutDocument
{
    public int Version { get; set; } = 1;

    /// <summary>Disposition par moniteur (clé = identifiant stable du moniteur).</summary>
    public Dictionary<string, MonitorLayout> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Disposition d'un moniteur.</summary>
public sealed class MonitorLayout
{
    /// <summary>Nom lisible de l'écran (informatif).</summary>
    public string? Name { get; set; }

    /// <summary>Nom de périphérique Windows au moment de la dernière connexion (\\.\DISPLAY1…).</summary>
    public string? DeviceName { get; set; }

    /// <summary>Dernière taille connue en DIP (permet de recadrer si la résolution change).</summary>
    public double? LastWidth { get; set; }

    public double? LastHeight { get; set; }

    public DateTimeOffset? LastSeen { get; set; }

    public List<WidgetPlacement> Widgets { get; set; } = new();
}

/// <summary>Position d'une instance de widget sur un moniteur.</summary>
public sealed class WidgetPlacement
{
    /// <summary>Identifiant unique de l'instance (un même widget peut être ajouté plusieurs fois).</summary>
    public string InstanceId { get; set; } = string.Empty;

    /// <summary>Identifiant du widget (manifest « id »).</summary>
    public string WidgetId { get; set; } = string.Empty;

    /// <summary>Position et taille en DIP, relatives au coin supérieur gauche du moniteur.</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;

    /// <summary>Raccourci vers X, Y, Width, Height (non enregistré : ces quatre valeurs le sont déjà).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RectD Rect
    {
        get => new(X, Y, Width, Height);
        set
        {
            X = value.X;
            Y = value.Y;
            Width = value.Width;
            Height = value.Height;
        }
    }

    /// <summary>Nouvel identifiant d'instance court (12 caractères hexadécimaux).</summary>
    public static string NewInstanceId() => Guid.NewGuid().ToString("N")[..12];
}
