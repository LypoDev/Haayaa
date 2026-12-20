using Haayaa.Core.Diagnostics;
using Haayaa.Core.Layout;
using Haayaa.Native.Monitors;

namespace Haayaa.Host.Widgets;

/// <summary>
/// Disposition proposée au premier lancement : quelques widgets intégrés en deux colonnes,
/// contre le bord droit de l'écran principal (là où le bureau a rarement des icônes).
/// </summary>
public static class DefaultLayout
{
    private const double Margin = 32;
    private const double Gap = 16;

    /// <summary>Widgets par colonne, de la droite vers la gauche.</summary>
    private static readonly string[][] s_columns =
    {
        new[] { "haayaa.clock", "haayaa.weather", "haayaa.media" },
        new[] { "haayaa.calendar", "haayaa.system-monitor", "haayaa.todo" },
    };

    public static void Apply(AppHost app)
    {
        var monitor = app.Desktop.PrimaryHost?.Monitor ?? DisplayMonitors.GetAll().FirstOrDefault(m => m.IsPrimary);
        if (monitor is null)
        {
            return;
        }

        var s = monitor.Scale;
        var b = monitor.Bounds;
        var wa = monitor.WorkArea;
        var area = new RectD((wa.Left - b.Left) / s, (wa.Top - b.Top) / s, wa.Width / s, wa.Height / s);
        var layout = app.Layout;
        var right = area.Right - Margin;
        var added = 0;

        foreach (var column in s_columns)
        {
            var packages = column.Select(app.Catalog.Find).Where(p => p is not null).ToList();
            if (packages.Count == 0)
            {
                continue;
            }

            var width = packages.Max(p => p!.Manifest.DefaultSize.Width);
            var x = LayoutGeometry.Snap(right - width, 16);
            if (x < area.X + Margin)
            {
                break;
            }

            var y = area.Y + Margin;
            foreach (var package in packages)
            {
                var manifest = package!.Manifest;
                var size = manifest.DefaultSize;
                if (y + size.Height > area.Bottom - Margin)
                {
                    break;
                }

                // Colonne alignée : chaque widget prend la largeur de la colonne quand son manifeste le permet.
                var w = size.Width;
                if (manifest.Resizable && manifest.EffectiveMinSize.Width <= width && manifest.EffectiveMaxSize.Width >= width)
                {
                    w = width;
                }

                layout.Add(monitor.Key, new WidgetPlacement
                {
                    InstanceId = WidgetPlacement.NewInstanceId(),
                    WidgetId = package.Id,
                    X = x + (width - w),
                    Y = LayoutGeometry.Snap(y, 16),
                    Width = w,
                    Height = size.Height,
                });
                added++;
                y += size.Height + Gap;
            }

            right = x - Gap;
        }

        if (added > 0)
        {
            Log.Info($"[disposition] premier lancement : {added} widget(s) placé(s) sur {monitor.FriendlyName}");
            layout.SaveNow();
        }
    }
}
