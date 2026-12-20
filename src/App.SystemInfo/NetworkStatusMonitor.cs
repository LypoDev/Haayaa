using System.Net.NetworkInformation;
using System.Net.Sockets;
using Haayaa.Core.Diagnostics;
using Windows.Networking.Connectivity;
using WinRtNetworkInformation = Windows.Networking.Connectivity.NetworkInformation;

namespace Haayaa.SystemInfo;

public enum NetworkKind
{
    None,
    Ethernet,
    WiFi,
    Cellular,
    Other,
}

/// <summary>Connexion réseau principale.</summary>
/// <param name="Internet">Accès à Internet confirmé par Windows.</param>
/// <param name="Limited">Connecté mais sans Internet (réseau local seulement, portail captif…).</param>
/// <param name="SignalBars">Force du signal sans fil (0 à 5), null pour une connexion filaire.</param>
public sealed record NetworkStatus(
    NetworkKind Kind,
    bool Internet,
    bool Limited,
    string Name,
    int? SignalBars,
    string? AdapterName,
    string? IPv4,
    long? SpeedBitsPerSecond)
{
    public static readonly NetworkStatus Disconnected = new(NetworkKind.None, false, false, "Non connecté", null, null, null, null);
}

/// <summary>
/// Suit la connexion réseau principale (Windows.Networking.Connectivity + System.Net.NetworkInformation).
/// Le nom d'un réseau Wi-Fi n'est volontairement pas lu : depuis Windows 11 24H2 cette lecture déclenche une demande
/// d'accès à la position.
/// </summary>
public sealed class NetworkStatusMonitor : IDisposable
{
    private readonly object _lock = new();
    private NetworkStatus _current = NetworkStatus.Disconnected;
    private bool _disposed;

    public NetworkStatusMonitor()
    {
        try
        {
            WinRtNetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        }
        catch (Exception ex)
        {
            Log.Warn("[réseau] suivi des changements indisponible : " + ex.Message);
        }

        Refresh();
    }

    /// <summary>La connexion a changé (thread quelconque).</summary>
    public event Action<NetworkStatus>? Changed;

    public NetworkStatus Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>Relit l'état de la connexion (et prévient les abonnés s'il a changé).</summary>
    public NetworkStatus Refresh()
    {
        var status = Read();
        bool changed;
        lock (_lock)
        {
            changed = status != _current;
            _current = status;
        }

        if (changed && !_disposed)
        {
            Changed?.Invoke(status);
        }

        return status;
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            WinRtNetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        }
        catch (Exception)
        {
            // Sans importance à l'arrêt.
        }
    }

    private void OnNetworkStatusChanged(object? sender)
    {
        if (!_disposed)
        {
            // Windows signale souvent plusieurs changements de suite : petite attente avant de relire.
            _ = Task.Delay(400).ContinueWith(_ => Refresh(), TaskScheduler.Default);
        }
    }

    private static NetworkStatus Read()
    {
        try
        {
            var profile = WinRtNetworkInformation.GetInternetConnectionProfile();
            var level = profile?.GetNetworkConnectivityLevel() ?? NetworkConnectivityLevel.None;
            if (profile is null || level == NetworkConnectivityLevel.None)
            {
                // Pas d'Internet : un autre profil peut offrir un accès local.
                profile = WinRtNetworkInformation.GetConnectionProfiles()
                    .FirstOrDefault(p => p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None);
                level = profile?.GetNetworkConnectivityLevel() ?? NetworkConnectivityLevel.None;
            }

            if (profile is null || level == NetworkConnectivityLevel.None)
            {
                return NetworkStatus.Disconnected;
            }

            var iana = profile.NetworkAdapter?.IanaInterfaceType ?? 0;
            var kind = profile.IsWlanConnectionProfile ? NetworkKind.WiFi
                : profile.IsWwanConnectionProfile ? NetworkKind.Cellular
                : iana == 6 ? NetworkKind.Ethernet
                : NetworkKind.Other;
            int? bars = kind is NetworkKind.WiFi or NetworkKind.Cellular ? profile.GetSignalBars() : null;
            var name = kind switch
            {
                NetworkKind.WiFi => "Wi-Fi",
                NetworkKind.Cellular => "Réseau mobile",
                NetworkKind.Ethernet => "Ethernet",
                _ => SafeProfileName(profile) ?? "Réseau",
            };

            string? adapterName = null;
            string? ipv4 = null;
            long? speed = null;
            if (profile.NetworkAdapter?.NetworkAdapterId is { } adapterId)
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(n => Guid.TryParse(n.Id, out var g) && g == adapterId);
                if (nic is not null)
                {
                    adapterName = nic.Description;
                    speed = nic.Speed > 0 ? nic.Speed : null;
                    ipv4 = nic.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
                }
            }

            var internet = level == NetworkConnectivityLevel.InternetAccess;
            return new NetworkStatus(kind, internet, !internet, name, bars, adapterName, ipv4, speed);
        }
        catch (Exception ex)
        {
            Log.Debug("[réseau] lecture de l'état : " + ex.Message);
            return NetworkStatus.Disconnected;
        }
    }

    private static string? SafeProfileName(ConnectionProfile profile)
    {
        try
        {
            return string.IsNullOrWhiteSpace(profile.ProfileName) ? null : profile.ProfileName;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
