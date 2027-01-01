using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;

namespace Haayaa.Core.Widgets;

/// <summary>Widget proposé dans la galerie.</summary>
/// <param name="Package">Nom de son archive dans la galerie.</param>
/// <param name="Size">Taille de l'archive, en octets.</param>
/// <param name="Sha256">Empreinte de l'archive (64 chiffres hexadécimaux).</param>
public sealed record GalleryWidget(WidgetManifest Manifest, string Package, long Size, string Sha256)
{
    public string Id => Manifest.Id;

    /// <summary>La version installée de Haayaa suffit à ce widget.</summary>
    public bool IsSupported =>
        !Version.TryParse(Manifest.MinAppVersion, out var required) || !Version.TryParse(AppInfo.Version, out var current) || current >= required;

    /// <summary>Plus récent que cette version installée ?</summary>
    public bool IsNewerThan(WidgetManifest installed) => CompareVersions(Manifest.Version, installed.Version) > 0;

    /// <summary>Compare deux versions « 1.2.0 » ou « 1.2.0-beta.1 » (une préversion précède sa version finale).</summary>
    internal static int CompareVersions(string left, string right)
    {
        var (a, b) = (left.Split('-', '+'), right.Split('-', '+'));
        var order = Comparer<Version>.Default.Compare(Parse(a[0]), Parse(b[0]));
        return order != 0 ? order
            : left.Contains('-') != right.Contains('-') ? (left.Contains('-') ? -1 : 1)
            : string.CompareOrdinal(left, right);

        static Version Parse(string text) => Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
    }
}

/// <summary>Galerie injoignable ou téléchargement refusé : message destiné à l'utilisateur.</summary>
public sealed class WidgetGalleryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Galerie de widgets à télécharger : une liste (index.json) et une archive par widget, préparées par build/gallery.ps1 et
/// publiées sur la branche « gallery » du dépôt. Chaque archive est vérifiée avec l'empreinte donnée par la liste.
/// </summary>
public sealed partial class WidgetGallery : IDisposable
{
    private const int MaxIndexBytes = 2 * 1024 * 1024;

    private static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PackageTimeout = TimeSpan.FromMinutes(3);

    private readonly HttpClient? _http;
    private readonly string? _folder;

    /// <param name="address">Adresse HTTPS de la galerie, ou dossier (essai d'une galerie pas encore publiée).</param>
    /// <param name="handler">Transport HTTP de remplacement (tests).</param>
    public WidgetGallery(string address, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.IsFile)
        {
            _folder = Path.GetFullPath(address);
            return;
        }

        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("La galerie doit être en HTTPS.", nameof(address));
        }

        _http = new HttpClient(handler ?? new SocketsHttpHandler())
        {
            BaseAddress = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"),
            Timeout = Timeout.InfiniteTimeSpan, // délai propre à chaque demande
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(AppInfo.Name, AppInfo.Version));
    }

    [GeneratedRegex(@"^[a-z0-9][A-Za-z0-9._+-]*\.zip$")]
    private static partial Regex PackageRegex();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Regex();

    /// <summary>Télécharge la liste des widgets. Un widget mal décrit est écarté, pas les autres.</summary>
    public async Task<IReadOnlyList<GalleryWidget>> LoadAsync(CancellationToken token = default)
    {
        using var buffer = new MemoryStream();
        await ReadAsync("index.json", buffer, MaxIndexBytes, IndexTimeout, token).ConfigureAwait(false);
        return Parse(buffer.ToArray());
    }

    /// <summary>Télécharge l'archive d'un widget dans ce dossier, la vérifie et renvoie son chemin.</summary>
    public async Task<string> DownloadAsync(GalleryWidget widget, string directory, CancellationToken token = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N")[..10] + ".zip");
        try
        {
            string hash;
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                await ReadAsync(widget.Package, file, widget.Size, PackageTimeout, token).ConfigureAwait(false);
                file.Position = 0;
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
            }

            if (hash != widget.Sha256)
            {
                throw new WidgetGalleryException("Le fichier reçu n'est pas celui attendu. Réessayez dans quelques minutes.");
            }

            Log.Info($"[galerie] {widget.Package} téléchargé et vérifié ({widget.Size} octets)");
            return path;
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    public void Dispose() => _http?.Dispose();

    internal static IReadOnlyList<GalleryWidget> Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetProperty("format").GetInt32() != 1)
            {
                throw new WidgetGalleryException("Cette version de Haayaa ne sait pas lire la galerie. Mettez Haayaa à jour.");
            }

            return doc.RootElement.GetProperty("widgets").EnumerateArray()
                .Select(Read)
                .OfType<GalleryWidget>()
                .DistinctBy(w => w.Id)
                .OrderBy(w => w.Manifest.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new WidgetGalleryException("La liste des widgets disponibles est illisible. Réessayez plus tard.", ex);
        }
    }

    private static GalleryWidget? Read(JsonElement entry)
    {
        try
        {
            var manifest = entry.GetProperty("manifest").Deserialize<WidgetManifest>(JsonDefaults.Files);
            var package = entry.GetProperty("package").GetString() ?? string.Empty;
            var size = entry.GetProperty("size").GetInt64();
            var sha256 = entry.GetProperty("sha256").GetString() ?? string.Empty;

            // Un widget qui demande un Haayaa plus récent est proposé quand même, avec cette précision.
            var required = manifest?.MinAppVersion;
            if (manifest is not null)
            {
                manifest.MinAppVersion = null;
            }

            var validation = ManifestValidator.Validate(manifest);
            if (!validation.IsValid || !PackageRegex().IsMatch(package) || !Sha256Regex().IsMatch(sha256) || size is <= 0 or > WidgetInstaller.MaxPackageBytes)
            {
                Log.Warn($"[galerie] widget écarté ({manifest?.Id}) : {string.Join(" ", validation.Errors)}");
                return null;
            }

            manifest!.MinAppVersion = required;
            return new GalleryWidget(manifest, package, size, sha256);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            Log.Warn("[galerie] widget écarté : " + ex.Message);
            return null;
        }
    }

    private async Task ReadAsync(string name, Stream target, long maxBytes, TimeSpan timeout, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try
        {
            await using var source = _http is not null
                ? await _http.GetStreamAsync(name, limit.Token).ConfigureAwait(false)
                : File.OpenRead(Path.Combine(_folder!, name));
            var chunk = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(chunk, limit.Token).ConfigureAwait(false)) > 0)
            {
                if ((maxBytes -= read) < 0)
                {
                    throw new WidgetGalleryException("Le fichier reçu est plus gros que prévu. Réessayez dans quelques minutes.");
                }

                await target.WriteAsync(chunk.AsMemory(0, read), limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException ||
                                   (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new WidgetGalleryException("Impossible de joindre la galerie. Vérifiez votre connexion à Internet.", ex);
        }
    }
}
