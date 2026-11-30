using CapPo.Core.Detection;

namespace CapPo.Core.Tests;

/// <summary>How long the monitor waits before checking again.</summary>
public sealed class PortalMonitorTests : IAsyncDisposable
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(15);

    private readonly PortalDetector _detector = new();
    private readonly PortalMonitor _monitor;

    public PortalMonitorTests() =>
        _monitor = new PortalMonitor(_detector) { PortalPollInterval = Poll, RecheckInterval = Recheck };

    public async ValueTask DisposeAsync()
    {
        await _monitor.DisposeAsync();
        await _detector.DisposeAsync();
    }

    // Long after the settling time that follows a network change.
    private static DateTimeOffset Later => DateTimeOffset.Now.AddHours(1);

    [Fact]
    public void WithASignInWindowOpenOneTimeoutDoesntSlowTheChecking()
    {
        _monitor.KeepPolling = true;
        // As on United Guest: a probe timed out on the portal's network while the window was open.
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Unreachable, Later));
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.NoNetwork, Later));
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Portal, Later));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Online, Later));
    }

    [Fact]
    public void WithoutASignInWindowItSettlesBackToTheRecheck()
    {
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Portal, Later));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Unreachable, Later));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.NoNetwork, Later));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Online, Later));
    }
}
