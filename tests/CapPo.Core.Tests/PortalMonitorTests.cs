using CapPo.Core.Detection;

namespace CapPo.Core.Tests;

/// <summary>How long the monitor waits before checking again.</summary>
public sealed class PortalMonitorTests : IAsyncDisposable
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan QuietPoll = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(15);

    private readonly PortalDetector _detector = new();
    private readonly PortalMonitor _monitor;

    public PortalMonitorTests() => _monitor = new PortalMonitor(_detector)
    {
        PortalPollInterval = Poll,
        QuietPollInterval = QuietPoll,
        QuietAfter = TimeSpan.FromMinutes(5),
        RecheckInterval = Recheck,
    };

    public async ValueTask DisposeAsync()
    {
        await _monitor.DisposeAsync();
        await _detector.DisposeAsync();
    }

    // Something just happened (the monitor was just made), or nothing has for an hour.
    private static DateTimeOffset Now => DateTimeOffset.Now;
    private static DateTimeOffset AnHourOfNothing => DateTimeOffset.Now.AddHours(1);

    [Fact]
    public void WithASignInWindowOpenOneTimeoutDoesntSlowTheChecking()
    {
        _monitor.KeepPolling = true;
        // As on United Guest: a probe timed out on the portal's network while the window was open.
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Unreachable, Now));
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.NoNetwork, Now));
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Portal, Now));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Online, Now));
    }

    [Fact]
    public void HeldForLongWithNothingHappeningItChecksAtTheQuietPace()
    {
        // As on a flight's messaging plan: a portal to CapPo, for hours.
        _monitor.KeepPolling = true;
        Assert.Equal(QuietPoll, _monitor.NextDelay(NetworkState.Portal, AnHourOfNothing));
        Assert.Equal(QuietPoll, _monitor.NextDelay(NetworkState.Unreachable, AnHourOfNothing));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Online, AnHourOfNothing));
    }

    [Fact]
    public void ActivityInTheWindowBringsBackTheFastPace()
    {
        _monitor.NoteActivity();
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Portal, Now.AddMinutes(4)));
        Assert.Equal(QuietPoll, _monitor.NextDelay(NetworkState.Portal, Now.AddMinutes(6)));
    }

    [Fact]
    public void WithoutASignInWindowItSettlesBackToTheRecheck()
    {
        Assert.Equal(Poll, _monitor.NextDelay(NetworkState.Portal, Now));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Unreachable, AnHourOfNothing));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.NoNetwork, AnHourOfNothing));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Online, AnHourOfNothing));
    }
}
