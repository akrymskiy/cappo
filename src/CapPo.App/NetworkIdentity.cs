using CapPo.Core.Network;

namespace CapPo.App;

/// <summary>
/// Which network a check saw, to tell a drop and a return to the same network (a sign-in window stays) from a move to
/// another one (its page is for the old one). Wi-Fi goes by its name, so neither a VPN coming up nor a new address after
/// sign-in makes it another network; when Windows doesn't name one of them, by its DNS servers and gateways.
/// </summary>
/// <param name="Name">The network's name (Wi-Fi: its SSID), or null when Windows doesn't name it.</param>
internal sealed record NetworkIdentity(string AdapterId, string? Name, string Addresses)
{
    /// <param name="name">What CapPo calls the network: the adapter's own name when Windows doesn't name it.</param>
    public static NetworkIdentity? Of(ActiveNetwork? network, string name) => network is null
        ? null
        : new(network.AdapterId, name != network.AdapterName ? name : null,
            $"{string.Join(",", network.DnsServers)}|{string.Join(",", network.Gateways)}")
        {
            GatewayMac = network.GatewayMac,
        };

    /// <summary>The gateway's MAC address, when known: see <see cref="SamePlace"/>.</summary>
    public string? GatewayMac { get; init; }

    public bool SameAs(NetworkIdentity? other) =>
        other is not null
        && string.Equals(other.AdapterId, AdapterId, StringComparison.OrdinalIgnoreCase)
        && (Name is not null && other.Name is not null ? Name == other.Name : Addresses == other.Addresses);

    /// <summary>
    /// The same network at the same place: <see cref="SameAs"/>, and behind the same gateway when both know it. One
    /// café's "attwifi" isn't another's. Only for remembering a closed window; the window itself goes by
    /// <see cref="SameAs"/>, since a venue can have several access points.
    /// </summary>
    public bool SamePlace(NetworkIdentity? other) =>
        SameAs(other) && (GatewayMac is null || other!.GatewayMac is null || GatewayMac == other.GatewayMac);
}
