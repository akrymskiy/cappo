using System.Net;
using System.Net.NetworkInformation;

namespace CapPo.Core.Network;

/// <summary>
/// This PC's own addresses, on every adapter. The sign-in proxy refuses them as it refuses loopback: a portal's page
/// could otherwise point a name at the PC's LAN address (its DNS answers anything) and read local services listening
/// on all addresses, which the firewall doesn't stop, since the connection comes from the PC itself.
/// </summary>
public static class LocalAddresses
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
    private static readonly Lock s_lock = new();
    private static HashSet<IPAddress> s_addresses = [];
    private static bool s_read;
    private static long s_readAt;

    /// <summary>Whether <paramref name="address"/> is one of this PC's own (read again every few seconds).</summary>
    public static bool IsThisPc(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        // Scope IDs differ between how an address is reported and how it's resolved; compare without them.
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            address = new IPAddress(address.GetAddressBytes());
        return Current().Contains(address);
    }

    private static HashSet<IPAddress> Current()
    {
        lock (s_lock)
        {
            var now = Environment.TickCount64;
            if (!s_read || now - s_readAt > MaxAge.TotalMilliseconds)
            {
                s_addresses = Read();
                s_readAt = now;
                s_read = true;
            }
            return s_addresses;
        }
    }

    private static HashSet<IPAddress> Read()
    {
        var addresses = new HashSet<IPAddress>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    addresses.Add(address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? new IPAddress(address.GetAddressBytes()) : address);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Unknown for now: loopback is still refused by its own rule.
        }
        return addresses;
    }
}
