using System.Net.Http;
using System.Net.Http.Json;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Hue;
using Windows.Devices.Enumeration;

namespace Haayaa.Host.Services;

/// <summary>
/// Recherche des ponts Philips Hue : ils s'annoncent sur le réseau local (mDNS, service « _hue._tcp »). S'il reste muet, le
/// service de découverte de Philips Hue connaît l'adresse locale des ponts reliés à la même connexion Internet.
/// </summary>
internal static class HueBridgeFinder
{
    private const string OnlineAddress = "https://discovery.meethue.com/";
    private const string AddressProperty = "System.Devices.IpAddress";
    private const string PortProperty = "System.Devices.Dnssd.PortNumber";
    private const string TextProperty = "System.Devices.Dnssd.TextAttributes";

    /// <summary>Requête Windows « services annoncés par mDNS », limitée aux ponts Hue.</summary>
    private const string Query =
        "System.Devices.AepService.ProtocolId:=\"{4526e8c1-8aac-4153-9b16-55e86ada0e54}\" AND " +
        "System.Devices.Dnssd.Domain:=\"local\" AND System.Devices.Dnssd.ServiceName:=\"_hue._tcp\"";

    private static readonly TimeSpan s_searchTime = TimeSpan.FromSeconds(4);

    /// <summary>Après un premier pont, temps laissé aux autres pour s'annoncer.</summary>
    private static readonly TimeSpan s_othersTime = TimeSpan.FromMilliseconds(600);

    /// <param name="online">Interroger Philips Hue si le réseau local ne donne rien (à la demande de l'utilisateur seulement).</param>
    public static async Task<IReadOnlyList<HueBridgeAddress>> FindAsync(bool online, CancellationToken token)
    {
        var bridges = await FindOnNetworkAsync(token).ConfigureAwait(false);
        return bridges.Count == 0 && online ? await FindOnlineAsync(token).ConfigureAwait(false) : bridges;
    }

    private static async Task<IReadOnlyList<HueBridgeAddress>> FindOnNetworkAsync(CancellationToken token)
    {
        var bridges = new Dictionary<string, HueBridgeAddress>(StringComparer.OrdinalIgnoreCase);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = DeviceInformation.CreateWatcher(Query, new[] { AddressProperty, PortProperty, TextProperty }, DeviceInformationKind.AssociationEndpointService);
        watcher.Added += (_, service) =>
        {
            if (Read(service) is { } bridge)
            {
                lock (bridges)
                {
                    bridges[bridge.Id] = bridge;
                }

                first.TrySetResult();
            }
        };
        watcher.Updated += (_, _) => { }; // abonnement exigé par Windows
        watcher.Start();
        try
        {
            await Task.WhenAny(first.Task, Task.Delay(s_searchTime, token)).ConfigureAwait(false);
            await Task.Delay(first.Task.IsCompleted ? s_othersTime : TimeSpan.Zero, token).ConfigureAwait(false);
        }
        finally
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            {
                watcher.Stop();
            }
        }

        lock (bridges)
        {
            return bridges.Values.ToList();
        }
    }

    private static HueBridgeAddress? Read(DeviceInformation service)
    {
        var id = (service.Properties.GetValueOrDefault(TextProperty) as string[])?
            .FirstOrDefault(t => t.StartsWith("bridgeid=", StringComparison.OrdinalIgnoreCase))?["bridgeid=".Length..];
        var host = (service.Properties.GetValueOrDefault(AddressProperty) as string[])?.FirstOrDefault(a => a.Contains('.')); // IPv4
        return string.IsNullOrEmpty(id) || host is null
            ? null
            : new HueBridgeAddress(id.ToLowerInvariant(), host, service.Properties.GetValueOrDefault(PortProperty) is ushort port ? port : 443);
    }

    private static async Task<IReadOnlyList<HueBridgeAddress>> FindOnlineAsync(CancellationToken token)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var found = await http.GetFromJsonAsync<List<OnlineBridge>>(OnlineAddress, token).ConfigureAwait(false);
            return (found ?? new())
                .Where(b => !string.IsNullOrEmpty(b.Id) && !string.IsNullOrEmpty(b.InternalIpAddress))
                .Select(b => new HueBridgeAddress(b.Id!.ToLowerInvariant(), b.InternalIpAddress!, b.Port ?? 443))
                .ToList();
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Info("[hue] service de découverte de Philips Hue indisponible : " + ex.Message);
            return Array.Empty<HueBridgeAddress>();
        }
    }

    private sealed record OnlineBridge(string? Id, string? InternalIpAddress, int? Port);
}
