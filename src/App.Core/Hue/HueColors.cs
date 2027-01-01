using Haayaa.Core.Theme;

namespace Haayaa.Core.Hue;

/// <summary>Couleurs des lumières converties pour l'écran (pastilles des scènes).</summary>
public static class HueColors
{
    /// <summary>Teinte d'un point du diagramme CIE 1931, à pleine luminosité (« #rrggbb »).</summary>
    public static string FromXy(double x, double y)
    {
        if (y <= 0)
        {
            return "#ffffff";
        }

        // xyY (Y = 1) vers XYZ, puis sRGB linéaire (blanc D65).
        var (bigX, bigZ) = (x / y, (1 - x - y) / y);
        var r = Math.Max(0, 3.2404542 * bigX - 1.5371385 - 0.4985314 * bigZ);
        var g = Math.Max(0, -0.9692660 * bigX + 1.8760108 + 0.0415560 * bigZ);
        var b = Math.Max(0, 0.0556434 * bigX - 0.2040259 + 1.0572252 * bigZ);
        var max = Math.Max(r, Math.Max(g, b));
        return ToHex(Gamma(r / max), Gamma(g / max), Gamma(b / max));
    }

    /// <summary>Blanc d'une température donnée en mireds (153 : froid, 500 : chaud).</summary>
    public static string FromMirek(double mirek)
    {
        // Approximation de Tanner Helland, en centaines de kelvins.
        var t = 10_000 / Math.Clamp(mirek, 100, 1000);
        var r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        var g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        var b = t >= 66 ? 255 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return ToHex(r / 255, g / 255, b / 255);
    }

    private static double Gamma(double linear) => linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;

    private static string ToHex(double r, double g, double b) => new Rgb(ToByte(r), ToByte(g), ToByte(b)).ToHex();

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
