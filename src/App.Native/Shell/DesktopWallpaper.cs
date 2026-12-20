using System.Runtime.InteropServices;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>Mode d'affichage du fond d'écran (DESKTOP_WALLPAPER_POSITION).</summary>
public enum WallpaperPosition
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    Span = 5,
}

/// <summary>Fond d'écran d'un moniteur.</summary>
/// <param name="MonitorPath">Chemin d'interface du moniteur (\\?\DISPLAY#…).</param>
/// <param name="ImagePath">Image affichée (vide : couleur unie).</param>
/// <param name="BackgroundColor">Couleur de fond (0x00BBGGRR).</param>
public sealed record WallpaperInfo(string MonitorPath, RECT Bounds, string? ImagePath, WallpaperPosition Position, uint BackgroundColor);

/// <summary>Lecture du fond d'écran via l'interface IDesktopWallpaper (Windows 8+). À appeler sur un thread STA.</summary>
public static class DesktopWallpaper
{
    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);

        uint GetMonitorDevicePathCount();

        RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);

        void SetBackgroundColor(uint color);

        uint GetBackgroundColor();

        void SetPosition(WallpaperPosition position);

        WallpaperPosition GetPosition();
    }

    [ComImport]
    [Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass
    {
    }

    /// <summary>Fond d'écran de chaque moniteur connecté.</summary>
    public static IReadOnlyList<WallpaperInfo> GetAll()
    {
        var result = new List<WallpaperInfo>();
        IDesktopWallpaper? dw = null;
        try
        {
            dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            var position = dw.GetPosition();
            var background = dw.GetBackgroundColor();
            var count = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                string path;
                try
                {
                    path = dw.GetMonitorDevicePathAt(i);
                }
                catch (COMException)
                {
                    continue;
                }

                RECT rect;
                try
                {
                    rect = dw.GetMonitorRECT(path);
                }
                catch (COMException)
                {
                    continue; // moniteur inactif
                }

                string? image = null;
                try
                {
                    image = dw.GetWallpaper(path);
                }
                catch (COMException)
                {
                }

                result.Add(new WallpaperInfo(path, rect, string.IsNullOrWhiteSpace(image) ? null : image, position, background));
            }
        }
        finally
        {
            if (dw is not null)
            {
                Marshal.ReleaseComObject(dw);
            }
        }

        return result;
    }

    /// <summary>Copie interne du fond d'écran gérée par Windows (repli si le fichier d'origine n'existe plus).</summary>
    public static string TranscodedWallpaperPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
}
