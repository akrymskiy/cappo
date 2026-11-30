using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using CapPo.Core.Detection;
using CapPo.Core.Network;

namespace CapPo.Core.Tests;

/// <summary>Networks that stop answering halfway must not hold a check up, or end the checking.</summary>
public sealed class ProbeTimeoutTests : IDisposable
{
    // Takes connections (the backlog does that without accepting) and never answers.
    private readonly TcpListener _silent = new(IPAddress.Loopback, 0);

    public ProbeTimeoutTests() => _silent.Start();

    public void Dispose() => _silent.Dispose();

    private Uri SilentProxy => new($"http://127.0.0.1:{((IPEndPoint)_silent.LocalEndpoint).Port}");

    [Fact]
    public async Task ACaptivePortalApiThatNeverAnswersIsNoAnswer()
    {
        var ct = TestContext.Current.CancellationToken;
        using var probe = new ConnectivityProbe(SilentProxy, TimeSpan.FromSeconds(30));
        var watch = Stopwatch.StartNew();

        // Its own timeout running out used to surface as a cancellation, which ended CapPo's checking for good.
        var state = await probe.QueryApiAsync(new Uri("https://captive.example/api"), TimeSpan.FromMilliseconds(300), ct);

        Assert.Null(state);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}");
    }

    [Fact]
    public async Task AProbePageThatStallsAfterItsHeadersTimesOut()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        // Headers, then a body that never comes: as when the network goes away mid-answer.
        var serving = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(ct);
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nMicro"), ct);
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(static _ => { }, TaskScheduler.Default);
        }, ct);
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        // The server stands in for the proxy: an absolute-URL GET goes to it as is.
        using var probe = new ConnectivityProbe(new Uri($"http://127.0.0.1:{port}"), TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        var result = await probe.ProbeAsync(ct);

        Assert.Equal(ProbeOutcome.Unreachable, result.Outcome);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}");
    }

    [Fact]
    public void AnAdapterThatIsntWiFiHasNoRadioToTurnOff() =>
        Assert.False(WifiRadio.IsOff($"{{{Guid.NewGuid()}}}"));

    [Fact]
    public void AConnectedWiFiAdapterHasItsRadioOn()
    {
        var wifi = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(static n =>
            n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up);
        if (wifi is null)
            Assert.Skip("Needs a connected Wi-Fi adapter.");

        var phys = WifiRadio.Query(Guid.Parse(wifi.Id));
        Assert.NotNull(phys);
        Assert.NotEmpty(phys);
        Assert.False(WifiRadio.IsOff(wifi.Id));
    }
}
