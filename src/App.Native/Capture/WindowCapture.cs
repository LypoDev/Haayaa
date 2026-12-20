using System.Runtime.InteropServices;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Capture;

/// <summary>Image BGRA 32 bits (de haut en bas).</summary>
public sealed record BgraImage(byte[] Pixels, int Width, int Height)
{
    public int Stride => Width * 4;
}

/// <summary>
/// Captures d'écran à des fins de diagnostic : capture du contenu composé d'une fenêtre (PrintWindow avec
/// PW_RENDERFULLCONTENT, fonctionne même si la fenêtre est masquée) ou d'une zone de l'écran.
/// </summary>
public static class WindowCapture
{
    /// <summary>Capture une fenêtre (contenu DirectComposition inclus).</summary>
    public static BgraImage? CaptureWindow(IntPtr hwnd)
    {
        if (!User32.GetWindowRect(hwnd, out var r) || r.IsEmpty)
        {
            return null;
        }

        return CaptureInto(r.Width, r.Height, hdc => User32.PrintWindow(hwnd, hdc, Win32.PW_RENDERFULLCONTENT));
    }

    /// <summary>Capture une zone de l'écran tel qu'il est affiché.</summary>
    public static BgraImage? CaptureScreen(RECT area)
    {
        var screen = User32.GetDC(IntPtr.Zero);
        try
        {
            return CaptureInto(area.Width, area.Height,
                hdc => Gdi32.BitBlt(hdc, 0, 0, area.Width, area.Height, screen, area.Left, area.Top, Gdi32.SRCCOPY | 0x40000000 /* CAPTUREBLT */));
        }
        finally
        {
            User32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static BgraImage? CaptureInto(int width, int height, Func<IntPtr, bool> draw)
    {
        var screenDc = User32.GetDC(IntPtr.Zero);
        var memDc = Gdi32.CreateCompatibleDC(screenDc);
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // de haut en bas
                biPlanes = 1,
                biBitCount = 32,
            },
        };

        var bitmap = Gdi32.CreateDIBSection(screenDc, ref bmi, Gdi32.DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero)
        {
            Gdi32.DeleteDC(memDc);
            User32.ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }

        var old = Gdi32.SelectObject(memDc, bitmap);
        try
        {
            if (!draw(memDc))
            {
                return null;
            }

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // Le canal alpha renvoyé par GDI n'est pas fiable : on force l'opacité.
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            return new BgraImage(pixels, width, height);
        }
        finally
        {
            Gdi32.SelectObject(memDc, old);
            Gdi32.DeleteObject(bitmap);
            Gdi32.DeleteDC(memDc);
            User32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
