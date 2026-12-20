using System.Globalization;

namespace Haayaa.Core.Theme;

/// <summary>Couleur RVB 8 bits.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:x2}{G:x2}{B:x2}";

    public override string ToString() => ToHex();

    public static bool TryParse(string? text, out Rgb color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim().TrimStart('#');
        if (s.Length == 3)
        {
            s = string.Concat(s.Select(c => new string(c, 2)));
        }

        if (s.Length == 8)
        {
            s = s[2..]; // #AARRGGBB → on ignore l'alpha
        }

        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
        {
            return false;
        }

        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Luminance relative (WCAG), de 0 (noir) à 1 (blanc).</summary>
    public double Luminance
    {
        get
        {
            static double Channel(byte c)
            {
                var v = c / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);
        }
    }

    /// <summary>Rapport de contraste WCAG avec une autre couleur (1 à 21).</summary>
    public double ContrastWith(Rgb other)
    {
        var a = Luminance + 0.05;
        var b = other.Luminance + 0.05;
        return a > b ? a / b : b / a;
    }

    public (double H, double S, double L) ToHsl()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max - min < 1e-9)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h;
        if (max == r)
        {
            h = (g - b) / d + (g < b ? 6 : 0);
        }
        else if (max == g)
        {
            h = (b - r) / d + 2;
        }
        else
        {
            h = (r - g) / d + 4;
        }

        return (h * 60, s, l);
    }

    public static Rgb FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360.0;
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        if (s < 1e-9)
        {
            var v = (byte)Math.Round(l * 255);
            return new Rgb(v, v, v);
        }

        static double Hue(double p, double q, double t)
        {
            if (t < 0)
            {
                t += 1;
            }

            if (t > 1)
            {
                t -= 1;
            }

            if (t < 1.0 / 6)
            {
                return p + (q - p) * 6 * t;
            }

            if (t < 0.5)
            {
                return q;
            }

            return t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }

        var q2 = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p2 = 2 * l - q2;
        return new Rgb(
            (byte)Math.Round(Hue(p2, q2, h + 1.0 / 3) * 255),
            (byte)Math.Round(Hue(p2, q2, h) * 255),
            (byte)Math.Round(Hue(p2, q2, h - 1.0 / 3) * 255));
    }

    /// <summary>Mélange linéaire (t = 0 : cette couleur, t = 1 : l'autre).</summary>
    public Rgb Mix(Rgb other, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Rgb(
            (byte)Math.Round(R + (other.R - R) * t),
            (byte)Math.Round(G + (other.G - G) * t),
            (byte)Math.Round(B + (other.B - B) * t));
    }
}

/// <summary>Extraction et ajustement de palettes de couleurs (fond d'écran → thème des widgets).</summary>
public static class ColorPalette
{
    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);

    /// <summary>
    /// Extrait les couleurs dominantes d'une image BGRA (k-moyennes sur un échantillon de pixels),
    /// triées par importance (population).
    /// </summary>
    public static IReadOnlyList<(Rgb Color, double Weight)> Extract(ReadOnlySpan<byte> bgra, int width, int height, int count = 6)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
        {
            return Array.Empty<(Rgb, double)>();
        }

        // Échantillonnage régulier (au plus ~6000 pixels).
        var total = width * height;
        var stride = Math.Max(1, (int)Math.Sqrt(total / 6000.0));
        var samples = new List<(double R, double G, double B)>();
        for (var y = 0; y < height; y += stride)
        {
            for (var x = 0; x < width; x += stride)
            {
                var i = (y * width + x) * 4;
                samples.Add((bgra[i + 2], bgra[i + 1], bgra[i]));
            }
        }

        if (samples.Count == 0)
        {
            return Array.Empty<(Rgb, double)>();
        }

        count = Math.Clamp(count, 1, 12);
        // Initialisation déterministe : pixels répartis le long de l'échantillon trié par luminosité.
        var sorted = samples.OrderBy(s => s.R * 0.299 + s.G * 0.587 + s.B * 0.114).ToList();
        var centers = Enumerable.Range(0, count)
            .Select(k => sorted[(int)((k + 0.5) * sorted.Count / count)])
            .ToArray();
        var assignment = new int[samples.Count];

        for (var iteration = 0; iteration < 12; iteration++)
        {
            var changed = false;
            for (var i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                var best = 0;
                var bestDist = double.MaxValue;
                for (var k = 0; k < centers.Length; k++)
                {
                    var c = centers[k];
                    var d = (s.R - c.R) * (s.R - c.R) * 0.3 + (s.G - c.G) * (s.G - c.G) * 0.59 + (s.B - c.B) * (s.B - c.B) * 0.11;
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = k;
                    }
                }

                if (assignment[i] != best)
                {
                    assignment[i] = best;
                    changed = true;
                }
            }

            var sums = new (double R, double G, double B, int N)[centers.Length];
            for (var i = 0; i < samples.Count; i++)
            {
                var k = assignment[i];
                sums[k].R += samples[i].R;
                sums[k].G += samples[i].G;
                sums[k].B += samples[i].B;
                sums[k].N++;
            }

            for (var k = 0; k < centers.Length; k++)
            {
                if (sums[k].N > 0)
                {
                    centers[k] = (sums[k].R / sums[k].N, sums[k].G / sums[k].N, sums[k].B / sums[k].N);
                }
            }

            if (!changed && iteration > 0)
            {
                break;
            }
        }

        var counts = new int[centers.Length];
        foreach (var k in assignment)
        {
            counts[k]++;
        }

        var result = centers
            .Select((c, k) => (Color: new Rgb((byte)Math.Round(c.R), (byte)Math.Round(c.G), (byte)Math.Round(c.B)), Weight: counts[k] / (double)samples.Count))
            .Where(x => x.Weight > 0)
            .OrderByDescending(x => x.Weight)
            .ToList();

        // Fusion des couleurs presque identiques.
        var merged = new List<(Rgb Color, double Weight)>();
        foreach (var item in result)
        {
            var idx = merged.FindIndex(m => Distance(m.Color, item.Color) < 18);
            if (idx >= 0)
            {
                merged[idx] = (merged[idx].Color, merged[idx].Weight + item.Weight);
            }
            else
            {
                merged.Add(item);
            }
        }

        return merged;
    }

    /// <summary>
    /// Choisit une couleur d'accent dans la palette : la plus « vive » (saturée, ni trop sombre ni trop claire),
    /// pondérée par son importance. Null si la palette est grise.
    /// </summary>
    public static Rgb? PickAccent(IReadOnlyList<(Rgb Color, double Weight)> palette)
    {
        Rgb? best = null;
        var bestScore = 0.0;
        foreach (var (color, weight) in palette)
        {
            var (_, s, l) = color.ToHsl();
            var lightness = 1 - Math.Abs(l - 0.55) * 1.6;
            var score = s * Math.Max(0, lightness) * (0.35 + Math.Sqrt(weight));
            if (score > bestScore)
            {
                bestScore = score;
                best = color;
            }
        }

        return bestScore > 0.06 ? best : null;
    }

    /// <summary>Adapte un accent pour qu'il reste lisible sur un fond sombre ou clair.</summary>
    public static Rgb AdjustAccent(Rgb accent, bool darkTheme)
    {
        var (h, s, l) = accent.ToHsl();
        s = Math.Clamp(s, 0.35, 0.9);
        l = darkTheme ? Math.Clamp(l, 0.58, 0.78) : Math.Clamp(l, 0.36, 0.52);
        return Rgb.FromHsl(h, s, l);
    }

    /// <summary>Texte lisible (noir ou blanc) sur une couleur de fond.</summary>
    public static Rgb ReadableTextOn(Rgb background) =>
        background.ContrastWith(White) >= background.ContrastWith(new Rgb(11, 13, 26)) ? White : new Rgb(11, 13, 26);

    private static double Distance(Rgb a, Rgb b)
    {
        double dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return Math.Sqrt(dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11);
    }
}
