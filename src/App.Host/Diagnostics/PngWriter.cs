using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haayaa.Native.Capture;

namespace Haayaa.Host.Diagnostics;

/// <summary>Enregistre une image BGRA au format PNG (diagnostic, captures de vérification).</summary>
public static class PngWriter
{
    public static void Save(BgraImage image, string path, bool opaque = true)
    {
        var pixels = image.Pixels;
        if (opaque)
        {
            // Les captures GDI laissent souvent l'alpha à 0 : on force l'opacité pour un PNG lisible.
            pixels = (byte[])pixels.Clone();
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }
        }

        var source = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, pixels, image.Stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
