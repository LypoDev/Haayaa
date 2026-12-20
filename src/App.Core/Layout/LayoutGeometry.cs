namespace Haayaa.Core.Layout;

/// <summary>Calculs de géométrie de la disposition (DIP) : grille magnétique, contraintes, place libre.</summary>
public static class LayoutGeometry
{
    /// <summary>Arrondit à la grille (pas ≤ 1 : pas de grille).</summary>
    public static double Snap(double value, double grid) => grid <= 1 ? Math.Round(value) : Math.Round(value / grid) * grid;

    /// <summary>Garde le rectangle dans la zone (il est d'abord réduit s'il est plus grand qu'elle).</summary>
    public static RectD ClampToArea(RectD r, RectD area)
    {
        var w = Math.Min(r.Width, area.Width);
        var h = Math.Min(r.Height, area.Height);
        var x = Math.Clamp(r.X, area.X, area.Right - w);
        var y = Math.Clamp(r.Y, area.Y, area.Bottom - h);
        return new RectD(x, y, w, h);
    }

    /// <summary>Contraint une taille entre un minimum et un maximum.</summary>
    public static (double Width, double Height) ClampSize(double width, double height, double minW, double minH, double maxW, double maxH)
    {
        return (Math.Clamp(width, minW, Math.Max(minW, maxW)), Math.Clamp(height, minH, Math.Max(minH, maxH)));
    }

    /// <summary>
    /// Adapte une position après un changement de taille du moniteur : la position relative
    /// (proportion de l'espace libre) est conservée, la taille est inchangée.
    /// </summary>
    public static RectD Rescale(RectD r, double oldWidth, double oldHeight, double newWidth, double newHeight)
    {
        static double Map(double pos, double size, double oldExtent, double newExtent)
        {
            var oldFree = oldExtent - size;
            var newFree = newExtent - size;
            if (oldFree <= 0 || newFree <= 0)
            {
                return Math.Max(0, Math.Min(pos, newFree));
            }

            return Math.Round(Math.Clamp(pos / oldFree, 0, 1) * newFree);
        }

        if (oldWidth <= 0 || oldHeight <= 0)
        {
            return ClampToArea(r, new RectD(0, 0, newWidth, newHeight));
        }

        var x = Map(r.X, r.Width, oldWidth, newWidth);
        var y = Map(r.Y, r.Height, oldHeight, newHeight);
        return ClampToArea(new RectD(x, y, r.Width, r.Height), new RectD(0, 0, newWidth, newHeight));
    }

    /// <summary>
    /// Cherche une place libre pour un widget de la taille donnée, en parcourant la zone ligne par ligne
    /// (à partir du coin supérieur gauche, ou de <paramref name="preferred"/>). Si aucune place ne convient,
    /// renvoie une position en cascade.
    /// </summary>
    public static RectD FindFreeSpot(double width, double height, RectD area, IReadOnlyCollection<RectD> occupied,
        double grid = 16, double margin = 16, RectD? preferred = null)
    {
        width = Math.Min(width, area.Width);
        height = Math.Min(height, area.Height);
        var step = Math.Max(8, grid);

        bool Fits(RectD c)
        {
            var inflated = new RectD(c.X - margin / 2, c.Y - margin / 2, c.Width + margin, c.Height + margin);
            return !occupied.Any(o => o.Intersects(inflated));
        }

        if (preferred is { } p)
        {
            var candidate = ClampToArea(new RectD(p.X, p.Y, width, height), area);
            if (Fits(candidate))
            {
                return candidate;
            }
        }

        var startX = area.X + margin;
        var startY = area.Y + margin;
        for (var y = startY; y + height <= area.Bottom - margin / 2; y += step)
        {
            for (var x = startX; x + width <= area.Right - margin / 2; x += step)
            {
                var candidate = new RectD(Snap(x, grid), Snap(y, grid), width, height);
                candidate = ClampToArea(candidate, area);
                if (Fits(candidate))
                {
                    return candidate;
                }
            }
        }

        // Aucune place : cascade à partir du coin supérieur gauche.
        var offset = (occupied.Count % 10) * 32;
        return ClampToArea(new RectD(startX + offset, startY + offset, width, height), area);
    }
}
