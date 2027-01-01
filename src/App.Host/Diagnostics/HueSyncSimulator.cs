using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Faux Hue Sync pour les tests : les essais n'agissent jamais sur de vraies lumières. Mêmes messages que Hue Sync 1.13.1,
/// et mêmes particularités : la réponse au démarrage annonce encore l'ancien mode, chaque mode garde son intensité, le mode
/// et l'intensité ne se changent que pendant la synchronisation, et l'arrêt est annoncé plusieurs fois.
/// (Fichier partagé avec tests/App.Core.Tests.)
/// </summary>
public sealed class HueSyncSimulator : IDisposable
{
    private readonly object _gate = new();
    private readonly List<WebSocket> _clients = new();
    private readonly List<string> _commands = new();
    private readonly Dictionary<string, string> _intensities = new() { ["video"] = "moderate", ["games"] = "high", ["music"] = "moderate", ["scenes"] = "none" };
    private TcpListener? _listener;
    private string _state = "bridge_connected";
    private string _mode = "video";
    private int _brightness = 56;

    /// <summary>La synchronisation démarre ou s'arrête.</summary>
    public event Action<bool>? SyncingChanged;

    /// <summary>Port d'écoute (le même après <see cref="Close"/> puis <see cref="Open"/>).</summary>
    public int Port { get; private set; }

    /// <summary>Commandes reçues, dans l'ordre.</summary>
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

    /// <summary>Active l'option « Commande tierce ».</summary>
    public HueSyncSimulator Open()
    {
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync(_listener);
        return this;
    }

    /// <summary>Désactive l'option, ou quitte Hue Sync : les connexions sont coupées.</summary>
    public void Close()
    {
        _listener?.Stop();
        _listener = null;
        lock (_gate)
        {
            _clients.ForEach(c => c.Abort());
            _clients.Clear();
        }
    }

    /// <summary>Changement fait dans Hue Sync lui-même (pont perdu, mode choisi dans sa fenêtre…).</summary>
    public void Change(string? state = null, string? mode = null, int? brightness = null)
    {
        lock (_gate)
        {
            _state = state ?? _state;
            _mode = mode ?? _mode;
            _brightness = brightness ?? _brightness;
            Announce();
        }
    }

    public void Dispose() => Close();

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
        try
        {
            using (connection)
            {
                var stream = connection.GetStream();
                var request = new StringBuilder();
                var one = new byte[1];
                while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one).ConfigureAwait(false) == 1)
                {
                    request.Append((char)one[0]);
                }

                var key = request.ToString().Split("\r\n").First(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))[18..].Trim();
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\nServer: Hue Sync Public Control\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n")).ConfigureAwait(false);

                using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(5) });
                lock (_gate)
                {
                    _clients.Add(socket);
                    Announce();
                }

                var buffer = new byte[4096];
                while (true)
                {
                    var message = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                    if (message.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    await Task.Delay(5).ConfigureAwait(false); // Hue Sync ne répond pas instantanément
                    lock (_gate)
                    {
                        Execute(Encoding.UTF8.GetString(buffer, 0, message.Count));
                    }
                }

                lock (_gate)
                {
                    _clients.Remove(socket);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            // Connexion coupée par l'un ou l'autre.
        }
    }

    private void Execute(string json)
    {
        _commands.Add(json);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? Text(string name) => root.TryGetProperty("data", out var d) && d.TryGetProperty(name, out var v) ? v.GetString() : null;
        switch (root.GetProperty("command").GetString())
        {
            case "start_sync" when _state == "bridge_connected":
                _state = "syncing";
                SyncingChanged?.Invoke(true);
                Announce(); // encore l'ancien mode
                _mode = Text("mode") ?? _mode;
                _intensities[_mode] = Text("intensity") ?? _intensities[_mode];
                Announce();
                break;
            case "stop_sync" when _state == "syncing":
                _state = "bridge_connected";
                SyncingChanged?.Invoke(false);
                Announce();
                Announce();
                break;
            case "set_app_mode" when _state == "syncing":
                _mode = Text("mode") ?? _mode;
                Announce();
                break;
            case "set_intensity" when _state == "syncing":
                _intensities[_mode] = Text("intensity") ?? _intensities[_mode];
                Announce();
                break;
            case "inc_bri":
                _brightness = Math.Clamp(_brightness + root.GetProperty("data").GetProperty("step").GetInt32(), 0, 100);
                Announce();
                break;
        }
    }

    // Appelé dans le verrou : les messages partent dans l'ordre des changements.
    private void Announce()
    {
        var message = Encoding.UTF8.GetBytes(
            $$$"""{"event":"app_state_update", "data":{"state":"{{{_state}}}", "mode":"{{{_mode}}}", "intensity":"{{{_intensities[_mode]}}}", "bri":{{{_brightness}}}}}""");
        foreach (var client in _clients.Where(c => c.State == WebSocketState.Open).ToList())
        {
            try
            {
                client.SendAsync(message, WebSocketMessageType.Text, true, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Client parti : il sera retiré par sa propre boucle.
            }
        }
    }
}
