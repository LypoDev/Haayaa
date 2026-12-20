using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Shell;
using Haayaa.Native.Taskbar;

namespace Haayaa.Host.Dock;

/// <summary>
/// Chargement des icônes du dock sur un thread STA dédié (les appels au shell peuvent prendre plusieurs
/// dizaines de millisecondes) : l'interface ne se fige pas. Les images renvoyées sont gelées et mises en cache.
/// </summary>
public sealed class IconLoader : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Thread _thread;

    public IconLoader()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Haayaa.DockIcons" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Icône d'un élément du shell (exécutable, raccourci, « shell:AppsFolder\… ») d'environ <paramref name="pixels"/> pixels.</summary>
    public Task<ImageSource?> GetAsync(string parsingName, int pixels) =>
        _cache.GetOrAdd(parsingName + "|" + pixels, _ => Enqueue(() => ToImageSource(ShellIcons.GetIcon(parsingName, pixels))));

    /// <summary>Icône fournie par une fenêtre (repli quand l'exécutable n'est pas accessible).</summary>
    public Task<ImageSource?> GetWindowIconAsync(IntPtr hwnd) =>
        Enqueue(() =>
        {
            var hicon = TaskbarWindows.GetWindowIcon(hwnd);
            if (hicon == IntPtr.Zero)
            {
                return null;
            }

            var source = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        });

    /// <summary>Oublie les icônes en cache (ex. changement de taille des icônes).</summary>
    public void ClearCache() => _cache.Clear();

    public void Dispose() => _queue.CompleteAdding();

    private Task<ImageSource?> Enqueue(Func<ImageSource?> work)
    {
        var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try
                {
                    tcs.SetResult(work());
                }
                catch (Exception ex)
                {
                    Log.Debug("[dock] icône : " + ex.Message);
                    tcs.SetResult(null);
                }
            });
        }
        catch (InvalidOperationException)
        {
            tcs.SetResult(null); // arrêt en cours
        }

        return tcs.Task;
    }

    private void Run()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
        }
    }

    /// <summary>
    /// Icône claire et sans couleur (blanche, prévue pour la barre des tâches sombre, comme « Retirer le périphérique ») :
    /// presque invisible sur un fond clair. Ses pixels clairs non colorés sont passés en gris foncé (transparence conservée).
    /// Renvoie l'image d'origine si elle n'est pas concernée.
    /// </summary>
    public static PixelImage AdaptToLightBackground(PixelImage image) =>
        Core.Theme.IconContrast.DarkenLightMonochrome(image.Pixels, image.Premultiplied) is { } pixels ? image with { Pixels = pixels } : image;

    /// <summary>Image WPF (figée) d'une icône lue en pixels.</summary>
    public static ImageSource? ToImageSource(PixelImage? image)
    {
        if (image is null)
        {
            return null;
        }

        var format = image.Premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32;
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, format, null, image.Pixels, image.Width * 4);
        bmp.Freeze();
        return bmp;
    }
}
