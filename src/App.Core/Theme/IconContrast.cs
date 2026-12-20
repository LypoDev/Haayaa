namespace Haayaa.Core.Theme;

/// <summary>
/// Lisibilité des icônes de la zone de notification : beaucoup d'icônes système sont blanches, prévues pour la
/// barre des tâches sombre (ex. « Retirer le périphérique en toute sécurité »), et deviennent presque invisibles
/// sur un fond clair.
/// </summary>
public static class IconContrast
{
    /// <summary>Gris foncé appliqué aux pixels clairs (couleur du texte de Windows en thème clair).</summary>
    public const byte DarkGray = 0x2B;

    /// <summary>Part minimale de pixels clairs et non colorés (parmi les pixels visibles) pour recolorer l'icône.</summary>
    public const double LightShare = 0.85;

    /// <summary>
    /// Si l'icône (pixels BGRA 32 bits, éventuellement prémultipliés) est claire et sans couleur, renvoie une copie dont
    /// les pixels clairs sont gris foncé (transparence conservée) ; sinon <c>null</c> (icône lisible telle quelle).
    /// </summary>
    public static byte[]? DarkenLightMonochrome(byte[] bgra, bool premultiplied)
    {
        int visible = 0, light = 0;
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var a = bgra[i + 3];
            if (a < 48)
            {
                continue; // bords très transparents : non significatifs
            }

            visible++;
            if (IsLightGray(bgra, i, premultiplied))
            {
                light++;
            }
        }

        if (visible < 8 || light < visible * LightShare)
        {
            return null;
        }

        var copy = (byte[])bgra.Clone();
        for (var i = 0; i + 3 < copy.Length; i += 4)
        {
            var a = copy[i + 3];
            if (a == 0 || !IsLightGray(copy, i, premultiplied))
            {
                continue;
            }

            var c = premultiplied ? (byte)(DarkGray * a / 255) : DarkGray;
            copy[i] = c;
            copy[i + 1] = c;
            copy[i + 2] = c;
        }

        return copy;
    }

    /// <summary>Pixel clair (≥ 185 sur chaque composante) et peu saturé (écart ≤ 28).</summary>
    private static bool IsLightGray(byte[] p, int i, bool premultiplied)
    {
        int b = p[i], g = p[i + 1], r = p[i + 2], a = p[i + 3];
        if (premultiplied && a is > 0 and < 255)
        {
            b = Math.Min(255, b * 255 / a);
            g = Math.Min(255, g * 255 / a);
            r = Math.Min(255, r * 255 / a);
        }

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        return min >= 185 && max - min <= 28;
    }
}
