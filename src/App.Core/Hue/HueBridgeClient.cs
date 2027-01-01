using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Haayaa.Core.Hue;

/// <summary>Pont trouvé sur le réseau.</summary>
/// <param name="Id">Identifiant du pont (16 chiffres hexadécimaux), qui figure dans son certificat.</param>
public sealed record HueBridgeAddress(string Id, string Host, int Port = 443);

/// <summary>Pont associé à Haayaa.</summary>
/// <param name="Key">Clé remise par le pont quand l'utilisateur a appuyé sur son bouton.</param>
/// <param name="Certificate">Empreinte du certificat, pour un pont qui n'est pas signé par Philips Hue (null sinon).</param>
public sealed record HueBridgeAccount(HueBridgeAddress Address, string Key, string? Certificate);

/// <summary>Le pont ne reconnaît pas ou plus la clé de Haayaa.</summary>
public sealed class HueBridgeRefusedException() : Exception("Le pont Hue refuse la clé de Haayaa.");

/// <summary>
/// Dialogue avec un pont Hue sur le réseau local : API v2 en HTTPS. La clé ne part qu'après vérification du certificat ;
/// un échec de connexion, de vérification ou de commande se signale par une <see cref="HttpRequestException"/>.
/// </summary>
public sealed class HueBridgeClient : IDisposable
{
    private const string KeyHeader = "hue-application-key";

    /// <summary>Nom sous lequel Haayaa apparaît dans l'application Philips Hue (application#appareil).</summary>
    private const string DeviceType = "haayaa#windows";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private readonly HttpClient _http;

    /// <param name="key">Clé de Haayaa ; null pour en demander une.</param>
    /// <param name="certificate">Empreinte retenue à l'association ; null si le pont est signé par Philips Hue.</param>
    public HueBridgeClient(HueBridgeAddress address, string? key = null, string? certificate = null)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, // adresse du réseau local
            ConnectTimeout = TimeSpan.FromSeconds(4),
            ConnectCallback = ConnectAsync,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, presented, _, _) => presented is X509Certificate2 c && IsTrusted(c, address.Id, key, certificate),
            },
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttps, address.Host, address.Port).Uri,
            Timeout = Timeout.InfiniteTimeSpan, // le flux d'événements reste ouvert ; les autres demandes ont leur propre délai
        };
        if (key is not null)
        {
            _http.DefaultRequestHeaders.Add(KeyHeader, key);
        }
    }

    /// <summary>Empreinte du certificat présenté, s'il n'est pas signé par Philips Hue : à retenir avec la clé.</summary>
    public string? UnsignedCertificate { get; private set; }

    /// <summary>Demande une clé. Null tant que l'utilisateur n'a pas appuyé sur le bouton du pont.</summary>
    public async Task<string?> RequestKeyAsync(CancellationToken token)
    {
        var answer = await SendAsync(HttpMethod.Post, "api", new { devicetype = DeviceType }, token).ConfigureAwait(false);
        return (answer as JsonArray)?.FirstOrDefault()?["success"]?["username"]?.GetValue<string>();
    }

    /// <summary>Toutes les ressources du pont.</summary>
    public async Task<JsonArray> GetResourcesAsync(CancellationToken token) =>
        (await SendAsync(HttpMethod.Get, "clip/v2/resource", null, token).ConfigureAwait(false))?["data"] as JsonArray
        ?? throw new HttpRequestException("Réponse du pont Hue illisible.");

    /// <summary>Modifie une ressource (pièce, scène, synchronisation).</summary>
    public Task ChangeAsync(string type, string id, JsonObject change, CancellationToken token) =>
        SendAsync(HttpMethod.Put, $"clip/v2/resource/{type}/{id}", change, token);

    /// <summary>Ouvre le flux d'événements du pont.</summary>
    public async Task<Stream> OpenEventsAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "eventstream/clip/v2");
        request.Headers.Accept.ParseAdd("text/event-stream");
        var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
    }

    /// <summary>Lit les lots d'événements jusqu'à la fin du flux.</summary>
    public static async IAsyncEnumerable<JsonArray> ReadEventsAsync(Stream stream, [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(token).ConfigureAwait(false))
        {
            JsonArray? events = null;
            try
            {
                events = JsonNode.Parse(item.Data) as JsonArray;
            }
            catch (JsonException)
            {
                // Message inconnu : ignoré.
            }

            if (events is not null)
            {
                yield return events;
            }
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
            await request.Content.LoadIntoBufferAsync(token).ConfigureAwait(false); // longueur annoncée : le pont n'accepte pas d'envoi par morceaux
        }

        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        try
        {
            return await response.Content.ReadFromJsonAsync<JsonNode>(token).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException("Réponse du pont Hue illisible.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(RequestTimeout);
        try
        {
            var response = await _http.SendAsync(request, completion, limit.Token).ConfigureAwait(false);
            return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? throw new HueBridgeRefusedException()
                : response.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new HttpRequestException("Le pont Hue ne répond pas.");
        }
    }

    private bool IsTrusted(X509Certificate2 presented, string bridgeId, string? key, string? certificate)
    {
        if (!HueBridgeTrust.IsNamed(presented, bridgeId))
        {
            return false;
        }

        if (HueBridgeTrust.IsSignedBy(presented, HueBridgeTrust.Roots))
        {
            return true;
        }

        // Ancien pont, qui signe lui-même son certificat : accepté à l'association, puis reconnu à son empreinte.
        UnsignedCertificate = HueBridgeTrust.Fingerprint(presented);
        return key is null || UnsignedCertificate == certificate;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Le flux d'événements peut rester muet des heures : ces sondes révèlent une connexion morte (veille, pont débranché).
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
