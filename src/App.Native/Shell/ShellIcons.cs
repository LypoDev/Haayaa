using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>Image 32 bits BGRA, lignes de haut en bas (indépendante de WPF).</summary>
/// <param name="Premultiplied">Vrai si les couleurs sont prémultipliées par l'alpha.</param>
public sealed record PixelImage(int Width, int Height, byte[] Pixels, bool Premultiplied);

/// <summary>
/// Icônes haute résolution des éléments du shell via IShellItemImageFactory :
/// exécutables, raccourcis (.lnk) et applications du Store (« shell:AppsFolder\&lt;AUMID&gt; »).
/// À appeler depuis un thread STA.
/// </summary>
public static class ShellIcons
{
    /// <summary>Icône de l'élément <paramref name="parsingName"/>, la plus proche de <paramref name="size"/> pixels (null si indisponible).</summary>
    public static PixelImage? GetIcon(string parsingName, int size)
    {
        if (string.IsNullOrWhiteSpace(parsingName))
        {
            return null;
        }

        IShellItemImageFactory? factory = null;
        try
        {
            var iid = Shell32.IID_IShellItemImageFactory;
            if (Shell32.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory) != 0 || factory is null)
            {
                return null;
            }

            return GetImage(factory, size);
        }
        catch (Exception ex)
        {
            Log.Debug($"[icônes] {parsingName} : {ex.Message}");
            return null;
        }
        finally
        {
            if (factory is not null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    /// <summary>Image d'un élément du shell déjà ouvert (icône seule, au moins <paramref name="size"/> pixels si possible).</summary>
    public static PixelImage? GetImage(IShellItemImageFactory factory, int size)
    {
        var hr = factory.GetImage(new SIZE(size, size), Shell32.SIIGBF_ICONONLY | Shell32.SIIGBF_BIGGERSIZEOK, out var hbm);
        if (hr != 0 || hbm == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return FromHBitmap(hbm);
        }
        finally
        {
            Gdi32.DeleteObject(hbm);
        }
    }

    /// <summary>Copie les pixels d'un HBITMAP 32 bits (le bitmap reste à libérer par l'appelant).</summary>
    public static PixelImage? FromHBitmap(IntPtr hbm)
    {
        var pixels = ReadPixels32(hbm, out var w, out var h);
        return pixels is null ? null : Finish(pixels, w, h);
    }

    /// <summary>
    /// Pixels d'une icône (HICON) : couleurs 32 bits avec canal alpha, ou couleurs + masque de transparence
    /// (icônes anciennes). Null pour une icône monochrome ou illisible. L'icône reste à libérer par son propriétaire.
    /// </summary>
    public static PixelImage? FromHIcon(IntPtr hicon)
    {
        if (hicon == IntPtr.Zero || !GetIconInfo(hicon, out var info))
        {
            return null;
        }

        try
        {
            if (info.hbmColor == IntPtr.Zero)
            {
                return null;
            }

            var color = ReadPixels32(info.hbmColor, out var w, out var h);
            if (color is null)
            {
                return null;
            }

            var anyAlpha = false;
            for (var i = 3; i < color.Length; i += 4)
            {
                if (color[i] != 0)
                {
                    anyAlpha = true;
                    break;
                }
            }

            if (anyAlpha)
            {
                return Finish(color, w, h);
            }

            // Sans alpha : le masque (bit à 1 = transparent) donne la transparence.
            var mw = 0;
            var mh = 0;
            var mask = info.hbmMask != IntPtr.Zero ? ReadPixels32(info.hbmMask, out mw, out mh) : null;
            for (var i = 0; i < color.Length; i += 4)
            {
                var opaque = mask is null || mw != w || mh < h || mask[i] < 128;
                color[i + 3] = opaque ? (byte)255 : (byte)0;
                if (!opaque)
                {
                    color[i] = color[i + 1] = color[i + 2] = 0;
                }
            }

            return new PixelImage(w, h, color, Premultiplied: true);
        }
        catch (Exception ex)
        {
            Log.Debug("[icônes] HICON illisible : " + ex.Message);
            return null;
        }
        finally
        {
            if (info.hbmColor != IntPtr.Zero)
            {
                Gdi32.DeleteObject(info.hbmColor);
            }

            if (info.hbmMask != IntPtr.Zero)
            {
                Gdi32.DeleteObject(info.hbmMask);
            }
        }
    }

    /// <summary>Pixels BGRA 32 bits d'un bitmap, lignes de haut en bas (null si illisible).</summary>
    private static byte[]? ReadPixels32(IntPtr hbm, out int w, out int h)
    {
        w = h = 0;
        if (Shell32.GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight == 0)
        {
            return null;
        }

        w = bm.bmWidth;
        h = Math.Abs(bm.bmHeight);
        var bi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // lignes de haut en bas
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };

        var pixels = new byte[w * h * 4];
        var hdc = User32.GetDC(IntPtr.Zero);
        try
        {
            return Shell32.GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bi, Gdi32.DIB_RGB_COLORS) == 0 ? null : pixels;
        }
        finally
        {
            User32.ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    /// <summary>Interprète le canal alpha : absent (tout à zéro) → image opaque ; une couleur supérieure à l'alpha → non prémultiplié.</summary>
    private static PixelImage Finish(byte[] pixels, int w, int h)
    {
        var anyAlpha = false;
        var premultiplied = true;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a != 0)
            {
                anyAlpha = true;
            }

            if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a)
            {
                premultiplied = false;
            }
        }

        if (!anyAlpha)
        {
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            premultiplied = true;
        }

        return new PixelImage(w, h, pixels, premultiplied);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
}
