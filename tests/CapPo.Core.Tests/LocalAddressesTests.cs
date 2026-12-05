using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CapPo.Core.Network;
using CapPo.Core.Proxy;

namespace CapPo.Core.Tests;

/// <summary>The proxy refuses this PC's own addresses, not only loopback, but lets other private addresses through.</summary>
public sealed class LocalAddressesTests
{
    [Fact]
    public void ThisPcsOwnLanAddressIsRefused()
    {
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .Where(static n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(static n => n.GetIPProperties().UnicastAddresses)
            .Select(static u => u.Address)
            .FirstOrDefault(static a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        Assert.SkipWhen(own is null, "No adapter with an IPv4 address on this machine.");

        Assert.True(LocalAddresses.IsThisPc(own!));
        Assert.False(PortalProxy.IsAllowedByDefault(own!));
    }

    [Fact]
    public void AnotherPrivateAddressIsAllowed()
    {
        // Portals live on private addresses; 192.0.2.0/24 is documentation-only, so never this PC's.
        var portal = IPAddress.Parse("192.0.2.10");
        Assert.False(LocalAddresses.IsThisPc(portal));
        Assert.True(PortalProxy.IsAllowedByDefault(portal));
    }
}
