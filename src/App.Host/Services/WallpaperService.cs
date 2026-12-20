using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Theme;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Services;

/// <summary>Fond d'écran flouté d'un moniteur (pour l'effet « verre dépoli ») et sa palette.</summary>
/// <param name="Id">Identifiant (empreinte de l'image) utilisé dans l'URL /backdrop/&lt;id&gt;.jpg.</param>
public sealed record MonitorBackdrop(string MonitorKey, string Id, byte[] Jpeg, int Width, int Height,
    IReadOnlyList<(Rgb Color, double Weight)> Palette);

/// <summary>
/// Observe le fond d'écran (IDesktopWallpaper) : pour chaque moniteur, reconstitue l'image réellement affichée
/// (mode remplir/ajuster/étendre…), en réduit la taille, la floute et en extrait une palette de couleurs.
/// Actualisation sur changement de fond d'écran, d'écran, et vérification périodique (diaporama).
/// </summary>
public sealed class WallpaperService : IDisposable
{
    private const int BackdropWidth = 640;

    private readonly Func<IReadOnlyList<DisplayMonitor>> _monitors;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _poll;
    private readonly ConcurrentDictionary<string, MonitorBackdrop> _byMonitor = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _byId = new(StringComparer.Ordinal);
    private string _signature = string.Empty;
    private bool _busy;
    private bool _again;
    private bool _disposed;

    public WallpaperService(MessageWindow messageWindow, Func<IReadOnlyList<DisplayMonitor>> monitors)
    {
        _monitors = monitors;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RefreshAsync();
        };
        _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        _poll.Tick += (_, _) => _ = RefreshAsync();

        messageWindow.SettingChanged += (wParam, area) =>
        {
            if (wParam == Win32.SPI_SETDESKWALLPAPER || area is "ImmersiveColorSet" or "WindowsThemeElement")
            {
                RequestRefresh();
            }
        };
        messageWindow.DisplayChanged += RequestRefresh;
    }

    /// <summary>Les fonds ou palettes ont changé (thread UI).</summary>
    public event Action? Changed;

    /// <summary>Palette du moniteur principal (ou du premier moniteur connu).</summary>
    public IReadOnlyList<(Rgb Color, double Weight)> PrimaryPalette { get; private set; } = Array.Empty<(Rgb, double)>();

    public void Start()
    {
        _poll.Start();
        _ = RefreshAsync();
    }

    public MonitorBackdrop? GetBackdrop(string monitorKey) => _byMonitor.TryGetValue(monitorKey, out var b) ? b : null;

    /// <summary>Image floutée par identifiant (appelé depuis le serveur de ressources, tout thread).</summary>
    public byte[]? GetBackdropJpeg(string id) => _byId.TryGetValue(id, out var data) ? data : null;

    public void RequestRefresh()
    {
        if (_disposed)
        {
            return;
        }

        _debounce.Stop();
        _debounce.Start();
    }

    private sealed record Job(string Key, RECT Bounds, RECT VirtualBounds, string? ImagePath, WallpaperPosition Position,
        Color Background, bool IsPrimary);

    private async Task RefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (_busy)
        {
            _again = true;
            return;
        }

        _busy = true;
        try
        {
            var jobs = BuildJobs();
            var signature = string.Join("|", jobs.Select(Signature));
            if (signature == _signature)
            {
                return;
            }

            var results = await RunOnStaThread(() => jobs.Select(Render).ToList());
            if (_disposed)
            {
                return;
            }

            _signature = signature;
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in results)
            {
                _byMonitor[r.MonitorKey] = r;
                _byId[r.Id] = r.Jpeg;
                keep.Add(r.Id);
            }

            foreach (var key in _byMonitor.Keys.Where(k => !jobs.Any(j => string.Equals(j.Key, k, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                _byMonitor.TryRemove(key, out _);
            }

            // On garde aussi les anciennes images quelques instants (requêtes en cours) : purge au-delà de 16.
            if (_byId.Count > 16)
            {
                foreach (var id in _byId.Keys.Where(id => !keep.Contains(id)).Take(_byId.Count - 16).ToList())
                {
                    _byId.TryRemove(id, out _);
                }
            }

            var primary = jobs.FirstOrDefault(j => j.IsPrimary) ?? jobs.FirstOrDefault();
            PrimaryPalette = primary is not null && _byMonitor.TryGetValue(primary.Key, out var pb) ? pb.Palette : Array.Empty<(Rgb, double)>();
            Log.Info($"[fond d'écran] {results.Count} fond(s) analysé(s) ; palette : {string.Join(" ", PrimaryPalette.Select(p => p.Color.ToHex()))}");
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("[fond d'écran] analyse impossible", ex);
        }
        finally
        {
            _busy = false;
            if (_again && !_disposed)
            {
                _again = false;
                RequestRefresh();
            }
        }
    }

    private List<Job> BuildJobs()
    {
        var monitors = _monitors();
        if (monitors.Count == 0)
        {
            return new List<Job>();
        }

        IReadOnlyList<WallpaperInfo> infos;
        try
        {
            infos = DesktopWallpaper.GetAll();
        }
        catch (Exception ex)
        {
            Log.Debug("[fond d'écran] IDesktopWallpaper : " + ex.Message);
            infos = Array.Empty<WallpaperInfo>();
        }

        var virt = new RECT
        {
            Left = monitors.Min(m => m.Bounds.Left),
            Top = monitors.Min(m => m.Bounds.Top),
            Right = monitors.Max(m => m.Bounds.Right),
            Bottom = monitors.Max(m => m.Bounds.Bottom),
        };

        var jobs = new List<Job>();
        foreach (var m in monitors)
        {
            var info = infos.FirstOrDefault(i => string.Equals(i.MonitorPath, m.Key, StringComparison.OrdinalIgnoreCase))
                       ?? infos.FirstOrDefault(i => i.Bounds.Equals(m.Bounds));
            var path = info?.ImagePath;
            if (path is not null && !File.Exists(path))
            {
                path = File.Exists(DesktopWallpaper.TranscodedWallpaperPath) ? DesktopWallpaper.TranscodedWallpaperPath : null;
            }

            if (info is null && File.Exists(DesktopWallpaper.TranscodedWallpaperPath))
            {
                path = DesktopWallpaper.TranscodedWallpaperPath;
            }

            var bg = info?.BackgroundColor ?? 0;
            var color = Color.FromRgb((byte)(bg & 0xFF), (byte)((bg >> 8) & 0xFF), (byte)((bg >> 16) & 0xFF));
            jobs.Add(new Job(m.Key, m.Bounds, virt, path, info?.Position ?? WallpaperPosition.Fill, color, m.IsPrimary));
        }

        return jobs;
    }

    private static string Signature(Job j)
    {
        var stamp = string.Empty;
        if (j.ImagePath is not null)
        {
            try
            {
                var fi = new FileInfo(j.ImagePath);
                stamp = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
            }
            catch (Exception)
            {
            }
        }

        return $"{j.Key}:{j.Bounds}:{j.VirtualBounds}:{j.ImagePath}:{stamp}:{j.Position}:{j.Background}";
    }

    // ------------------------------------------------------------------ Rendu (thread STA dédié)

    private static MonitorBackdrop Render(Job job)
    {
        var mw = Math.Max(1, job.Bounds.Width);
        var mh = Math.Max(1, job.Bounds.Height);
        var scale = BackdropWidth / (double)mw;
        var w = BackdropWidth;
        var h = Math.Max(1, (int)Math.Round(mh * scale));

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(job.Background), null, new Rect(0, 0, w, h));
            var image = job.ImagePath is null ? null : LoadImage(job.ImagePath, mw, mh);
            if (image is not null)
            {
                DrawWallpaper(dc, image, job, scale, w, h);
            }
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var pixels = new byte[w * h * 4];
        rtb.CopyPixels(pixels, w * 4, 0);

        var palette = ColorPalette.Extract(pixels, w, h, 6);
        // Flou léger (≈ 18 DIP sur un écran 4K à 150 %) : le fond reste reconnaissable derrière les cartes.
        BoxBlur(pixels, w, h, Math.Max(2, w / 160), passes: 3);

        var blurred = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var encoder = new JpegBitmapEncoder { QualityLevel = 84 };
        encoder.Frames.Add(BitmapFrame.Create(blurred));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        var jpeg = ms.ToArray();
        var id = Convert.ToHexString(SHA256.HashData(jpeg))[..16].ToLowerInvariant();
        return new MonitorBackdrop(job.Key, id, jpeg, w, h, palette);
    }

    private static BitmapSource? LoadImage(string path, int monitorWidth, int monitorHeight)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];

            // Réduction préalable (performances) : on garde au moins 2× la taille de la vignette finale.
            var maxWidth = Math.Max(BackdropWidth * 2, 960);
            if (frame.PixelWidth > maxWidth * 1.5)
            {
                var s = maxWidth / (double)frame.PixelWidth;
                var scaled = new TransformedBitmap(frame, new ScaleTransform(s, s));
                scaled.Freeze();
                // On conserve la taille d'origine pour les modes « centrer » / « mosaïque ».
                return new SizedBitmap(scaled, frame.PixelWidth, frame.PixelHeight).Source;
            }

            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            Log.Debug($"[fond d'écran] image illisible ({path}) : {ex.Message}");
            return null;
        }
    }

    /// <summary>Associe à une image réduite sa taille d'origine (en pixels).</summary>
    private sealed class SizedBitmap
    {
        private static readonly ConditionalWeakTable<BitmapSource, Tuple<int, int>> s_sizes = new();

        public SizedBitmap(BitmapSource source, int originalWidth, int originalHeight)
        {
            Source = source;
            s_sizes.AddOrUpdate(source, Tuple.Create(originalWidth, originalHeight));
        }

        public BitmapSource Source { get; }

        public static (int Width, int Height) OriginalSize(BitmapSource source) =>
            s_sizes.TryGetValue(source, out var size) ? (size.Item1, size.Item2) : (source.PixelWidth, source.PixelHeight);
    }

    private static void DrawWallpaper(DrawingContext dc, BitmapSource image, Job job, double scale, int w, int h)
    {
        var (iw, ih) = SizedBitmap.OriginalSize(image);
        double mw = job.Bounds.Width, mh = job.Bounds.Height;
        Rect target;
        switch (job.Position)
        {
            case WallpaperPosition.Stretch:
                target = new Rect(0, 0, w, h);
                break;
            case WallpaperPosition.Fit:
            {
                var s = Math.Min(mw / iw, mh / ih);
                target = CenteredRect(iw * s * scale, ih * s * scale, w, h);
                break;
            }

            case WallpaperPosition.Center:
                target = CenteredRect(iw * scale, ih * scale, w, h);
                break;
            case WallpaperPosition.Tile:
            {
                var brush = new ImageBrush(image)
                {
                    TileMode = TileMode.Tile,
                    ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(0, 0, iw * scale, ih * scale),
                    Stretch = Stretch.Fill,
                };
                dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
                return;
            }

            case WallpaperPosition.Span:
            {
                double vw = job.VirtualBounds.Width, vh = job.VirtualBounds.Height;
                var s = Math.Max(vw / iw, vh / ih);
                var x = job.VirtualBounds.Left + (vw - iw * s) / 2 - job.Bounds.Left;
                var y = job.VirtualBounds.Top + (vh - ih * s) / 2 - job.Bounds.Top;
                target = new Rect(x * scale, y * scale, iw * s * scale, ih * s * scale);
                break;
            }

            default: // Fill
            {
                var s = Math.Max(mw / iw, mh / ih);
                target = CenteredRect(iw * s * scale, ih * s * scale, w, h);
                break;
            }
        }

        dc.DrawImage(image, target);
    }

    private static Rect CenteredRect(double width, double height, double areaWidth, double areaHeight) =>
        new((areaWidth - width) / 2, (areaHeight - height) / 2, width, height);

    /// <summary>Flou par boîtes successives (approximation d'un flou gaussien), sur une image BGRA opaque.</summary>
    internal static void BoxBlur(byte[] bgra, int width, int height, int radius, int passes)
    {
        var tmp = new byte[bgra.Length];
        for (var p = 0; p < passes; p++)
        {
            BlurPass(bgra, tmp, width, height, radius, horizontal: true);
            BlurPass(tmp, bgra, width, height, radius, horizontal: false);
        }

        for (var i = 3; i < bgra.Length; i += 4)
        {
            bgra[i] = 255;
        }
    }

    private static void BlurPass(byte[] src, byte[] dst, int width, int height, int radius, bool horizontal)
    {
        var lines = horizontal ? height : width;
        var length = horizontal ? width : height;
        var window = radius * 2 + 1;
        for (var line = 0; line < lines; line++)
        {
            int Index(int pos)
            {
                pos = Math.Clamp(pos, 0, length - 1);
                return horizontal ? (line * width + pos) * 4 : (pos * width + line) * 4;
            }

            int sb = 0, sg = 0, sr = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var i = Index(k);
                sb += src[i];
                sg += src[i + 1];
                sr += src[i + 2];
            }

            for (var pos = 0; pos < length; pos++)
            {
                var o = Index(pos);
                dst[o] = (byte)(sb / window);
                dst[o + 1] = (byte)(sg / window);
                dst[o + 2] = (byte)(sr / window);
                dst[o + 3] = 255;
                var add = Index(pos + radius + 1);
                var remove = Index(pos - radius);
                sb += src[add] - src[remove];
                sg += src[add + 1] - src[remove + 1];
                sr += src[add + 2] - src[remove + 2];
            }
        }
    }

    private static Task<T> RunOnStaThread<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(work());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Haayaa.WallpaperRender",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    public void Dispose()
    {
        _disposed = true;
        _debounce.Stop();
        _poll.Stop();
    }
}
