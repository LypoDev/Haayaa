using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Haayaa.Core.Hue;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Faux pont Hue pour les tests : API v2 en HTTPS, clé remise après un appui sur le bouton, événements annoncés aux clients.
/// Comme le vrai, il ignore les commandes des lumières qu'une synchronisation tient. Maison : un bureau (deux lumières, trois
/// scènes, zone de divertissement) et un salon (une lumière, une scène). Le certificat, signé par lui-même, est celui d'un
/// ancien pont. (Fichier partagé avec tests/App.Core.Tests.)
/// </summary>
public sealed class HueBridgeSimulator : IDisposable
{
    public const string BridgeId = "001788fffe000001";
    public const string Office = "room-bureau";
    public const string OfficeLights = "lumieres-bureau";
    public const string Lounge = "room-salon";
    public const string Stream = "divertissement-bureau";

    private readonly object _gate = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly Dictionary<string, JsonObject> _resources = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly List<string> _commands = new();
    private readonly List<TcpClient> _connections = new();
    private readonly List<SslStream> _listeners = new();
    private TcpListener? _listener;
    private int _keyRequests;

    public HueBridgeSimulator()
    {
        foreach (var resource in JsonNode.Parse("""
            [
              {"type":"bridge_home","id":"maison","children":[{"rid":"room-bureau","rtype":"room"},{"rid":"room-salon","rtype":"room"}],"services":[{"rid":"lumieres-maison","rtype":"grouped_light"}]},
              {"type":"room","id":"room-salon","metadata":{"name":"Salon"},"children":[{"rid":"appareil-3","rtype":"device"}],"services":[{"rid":"lumieres-salon","rtype":"grouped_light"}]},
              {"type":"room","id":"room-bureau","metadata":{"name":"Bureau"},"children":[{"rid":"appareil-1","rtype":"device"},{"rid":"appareil-2","rtype":"device"},{"rid":"interrupteur","rtype":"device"}],"services":[{"rid":"lumieres-bureau","rtype":"grouped_light"}]},
              {"type":"device","id":"interrupteur","metadata":{"name":"Interrupteur"},"services":[]},
              {"type":"light","id":"lumiere-1","owner":{"rid":"appareil-1","rtype":"device"},"on":{"on":true},"dimming":{"brightness":70}},
              {"type":"light","id":"lumiere-2","owner":{"rid":"appareil-2","rtype":"device"},"on":{"on":true},"dimming":{"brightness":70}},
              {"type":"light","id":"lumiere-3","owner":{"rid":"appareil-3","rtype":"device"},"on":{"on":false},"dimming":{"brightness":30}},
              {"type":"grouped_light","id":"lumieres-bureau","on":{"on":true},"dimming":{"brightness":70.2}},
              {"type":"grouped_light","id":"lumieres-salon","on":{"on":false},"dimming":{"brightness":0}},
              {"type":"grouped_light","id":"lumieres-maison","on":{"on":true},"dimming":{"brightness":70.2}},
              {"type":"scene","id":"scene-lecture","metadata":{"name":"Lecture"},"group":{"rid":"room-bureau","rtype":"room"},"palette":{"color":[],"color_temperature":[{"color_temperature":{"mirek":346},"dimming":{"brightness":100}}]},"status":{"active":"static"}},
              {"type":"scene","id":"scene-aurore","metadata":{"name":"Aurore boréale"},"group":{"rid":"room-bureau","rtype":"room"},"palette":{"color":[{"color":{"xy":{"x":0.17,"y":0.55}}},{"color":{"xy":{"x":0.16,"y":0.2}}},{"color":{"xy":{"x":0.28,"y":0.13}}}],"color_temperature":[]},"status":{"active":"inactive"}},
              {"type":"scene","id":"scene-savane","metadata":{"name":"Coucher de soleil sur la savane"},"group":{"rid":"room-bureau","rtype":"room"},"actions":[{"target":{"rid":"lumiere-1","rtype":"light"},"action":{"on":{"on":true},"color":{"xy":{"x":0.63,"y":0.34}}}},{"target":{"rid":"lumiere-2","rtype":"light"},"action":{"on":{"on":true},"color":{"xy":{"x":0.52,"y":0.43}}}}],"status":{"active":"inactive"}},
              {"type":"scene","id":"scene-detente","metadata":{"name":"Détente"},"group":{"rid":"room-salon","rtype":"room"},"palette":{"color":[],"color_temperature":[{"color_temperature":{"mirek":447}}]},"status":{"active":"inactive"}},
              {"type":"entertainment_configuration","id":"divertissement-bureau","metadata":{"name":"Bureau"},"status":"inactive","light_services":[{"rid":"lumiere-1","rtype":"light"},{"rid":"lumiere-2","rtype":"light"}]}
            ]
            """)!.AsArray().OfType<JsonObject>())
        {
            _resources[resource["id"]!.GetValue<string>()] = resource.DeepClone().AsObject();
        }
    }

    /// <summary>Port d'écoute (le même après <see cref="Close"/> puis <see cref="Open"/>, sauf <see cref="Move"/>).</summary>
    public int Port { get; private set; }

    public HueBridgeAddress Address => new(BridgeId, "127.0.0.1", Port);

    /// <summary>Le bouton est pressé à partir de la énième demande de clé (1 par défaut : aussitôt).</summary>
    public int PressAtRequest { get; set; } = 1;

    /// <summary>Commandes acceptées, dans l'ordre : « lumieres-bureau {"on":{"on":true}} ».</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate)
            {
                return _commands.ToList();
            }
        }
    }

    /// <summary>Nombre de demandes arrivées jusqu'au pont avec une clé.</summary>
    public int KeysSeen { get; private set; }

    public HueBridgeSimulator Open(int? port = null)
    {
        _listener = new TcpListener(IPAddress.Loopback, port ?? Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync(_listener);
        return this;
    }

    /// <summary>Débranche le pont.</summary>
    public void Close()
    {
        _listener?.Stop();
        _listener = null;
        lock (_gate)
        {
            _connections.ForEach(c => c.Dispose());
            _connections.Clear();
            _listeners.Clear();
        }
    }

    /// <summary>La box donne une autre adresse au pont.</summary>
    public void Move()
    {
        Close();
        Open(0);
    }

    /// <summary>Clés effacées, comme depuis le compte Philips Hue.</summary>
    public void ForgetKeys()
    {
        lock (_gate)
        {
            _keys.Clear();
        }
    }

    /// <summary>Changement venu d'ailleurs (interrupteur, application Philips Hue, synchronisation).</summary>
    public void Change(string id, string change)
    {
        lock (_gate)
        {
            Apply(id, JsonNode.Parse(change)!.AsObject());
        }
    }

    public void SetStreaming(bool active) => Change(Stream, $$"""{"status":"{{(active ? "active" : "inactive")}}"}""");

    public void Dispose()
    {
        Close();
        _certificate.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"C=NL, O=Philips Hue, CN={BridgeId}", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null); // clé enregistrée : Windows l'exige d'un serveur
    }

    // ------------------------------------------------------------------ HTTP

    private async Task AcceptAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                _ = ServeAsync(await listener.AcceptTcpClientAsync().ConfigureAwait(false));
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Écoute arrêtée.
        }
    }

    private async Task ServeAsync(TcpClient connection)
    {
        lock (_gate)
        {
            _connections.Add(connection);
        }

        try
        {
            using (connection)
            await using (var stream = new SslStream(connection.GetStream()))
            {
                await stream.AuthenticateAsServerAsync(_certificate).ConfigureAwait(false);
                while (await ReadRequestAsync(stream).ConfigureAwait(false) is { } request)
                {
                    await AnswerAsync(stream, request).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
        {
            // Connexion coupée, ou certificat refusé par le client.
        }
    }

    private static async Task<Request?> ReadRequestAsync(Stream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!(head.Length > 3 && head[^1] == '\n' && head[^3] == '\n'))
        {
            if (await stream.ReadAsync(one).ConfigureAwait(false) == 0)
            {
                return null;
            }

            head.Append((char)one[0]);
        }

        var lines = head.ToString().Split("\r\n");
        string? Header(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim();
        var body = new byte[int.Parse(Header("Content-Length") ?? "0", System.Globalization.CultureInfo.InvariantCulture)];
        await stream.ReadExactlyAsync(body).ConfigureAwait(false);
        var start = lines[0].Split(' ');
        return new Request(start[0], start[1].TrimStart('/'), Header("hue-application-key"), body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject);
    }

    private async Task AnswerAsync(SslStream stream, Request request)
    {
        var status = "200 OK";
        var body = """{"errors":[],"data":[]}""";
        lock (_gate)
        {
            KeysSeen += request.Key is null ? 0 : 1;
            if (request is { Method: "POST", Path: "api" })
            {
                body = ++_keyRequests >= PressAtRequest ? GiveKey() : """[{"error":{"type":101,"address":"","description":"link button not pressed"}}]""";
            }
            else if (request.Key is null || !_keys.Contains(request.Key))
            {
                status = "403 Forbidden";
            }
            else if (request.Path == "eventstream/clip/v2")
            {
                _listeners.Add(stream);
                Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\n\r\n: hi\n\n");
                return;
            }
            else if (request is { Method: "GET", Path: "clip/v2/resource" })
            {
                body = new JsonObject { ["errors"] = new JsonArray(), ["data"] = new JsonArray(_resources.Values.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString();
            }
            else if (request is { Method: "PUT", Body: { } change } && _resources.ContainsKey(request.Path.Split('/')[^1]))
            {
                Execute(request.Path.Split('/')[^1], change);
            }
            else
            {
                status = "404 Not Found";
            }
        }

        var bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n\r\n")).ConfigureAwait(false);
        await stream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private string GiveKey()
    {
        var key = Guid.NewGuid().ToString("N");
        _keys.Add(key);
        _keyRequests = 0;
        return new JsonArray(new JsonObject { ["success"] = new JsonObject { ["username"] = key } }).ToJsonString();
    }

    // ------------------------------------------------------------------ Maison

    private void Execute(string id, JsonObject change)
    {
        _commands.Add($"{id} {change.ToJsonString()}");
        var streaming = _resources[Stream]["status"]!.GetValue<string>() == "active";
        switch (_resources[id]["type"]!.GetValue<string>())
        {
            case "entertainment_configuration" when change["action"]?.GetValue<string>() == "stop":
                Apply(id, new JsonObject { ["status"] = "inactive" });
                break;
            case "scene" when !(streaming && RoomOf(id) == Office):
                foreach (var scene in _resources.Values.Where(r => r["type"]!.GetValue<string>() == "scene" && RoomOf(r["id"]!.GetValue<string>()) == RoomOf(id)).ToList())
                {
                    var active = scene["id"]!.GetValue<string>() == id ? "static" : "inactive";
                    Apply(scene["id"]!.GetValue<string>(), new JsonObject { ["status"] = new JsonObject { ["active"] = active } });
                }

                Apply(_resources[RoomOf(id)]["services"]![0]!["rid"]!.GetValue<string>(), new JsonObject { ["on"] = new JsonObject { ["on"] = true } });
                break;
            case "grouped_light" when !(streaming && id == OfficeLights):
                Apply(id, change);
                break;
        }
    }

    private string RoomOf(string scene) => _resources[scene]["group"]!["rid"]!.GetValue<string>();

    private void Apply(string id, JsonObject change)
    {
        var resource = _resources[id];
        foreach (var (name, value) in change)
        {
            resource[name] = value?.DeepClone();
        }

        var data = change.DeepClone().AsObject();
        data["id"] = id;
        data["type"] = resource["type"]!.DeepClone();
        var events = new JsonArray(new JsonObject { ["type"] = "update", ["id"] = Guid.NewGuid().ToString(), ["data"] = new JsonArray(data) });
        foreach (var listener in _listeners.ToList())
        {
            try
            {
                Write(listener, $"id: 1:0\ndata: {events.ToJsonString()}\n\n");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                _listeners.Remove(listener);
            }
        }
    }

    private static void Write(SslStream stream, string text)
    {
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush();
    }

    private sealed record Request(string Method, string Path, string? Key, JsonObject? Body);
}
