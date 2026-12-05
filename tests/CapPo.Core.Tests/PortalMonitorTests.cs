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

    private int _flushes;

    public PortalMonitorTests() => _monitor = new PortalMonitor(_detector)
    {
        FlushDnsCache = () => ++_flushes > 0,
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

    private static DetectionResult Result(NetworkState state) => new(state, null, null, "", DateTimeOffset.Now);

    private List<DetectionResult> SignIns()
    {
        var signIns = new List<DetectionResult>();
        _monitor.SignedIn += signIns.Add;
        return signIns;
    }

    [Fact]
    public void OnlineRightAfterAPortalIsASignIn()
    {
        var signIns = SignIns();
        _monitor.Publish(Result(NetworkState.Portal));
        _monitor.Publish(Result(NetworkState.Online));
        Assert.Single(signIns);
        Assert.Equal(1, _flushes);
    }

    [Theory]
    [InlineData(NetworkState.Unreachable)]
    [InlineData(NetworkState.NoNetwork)]
    public void ACheckInBetweenStillCountsTheSignIn(NetworkState between)
    {
        // As at Trailborn Grand Canyon: one probe timed out between the portal and online, and the flush was skipped.
        var signIns = SignIns();
        _monitor.Publish(Result(NetworkState.Portal));
        _monitor.Publish(Result(between));
        _monitor.Publish(Result(NetworkState.Online));
        Assert.Single(signIns);
        Assert.Equal(1, _flushes);
    }

    [Fact]
    public void OnlineWithNoPortalBeforeIsNoSignIn()
    {
        var signIns = SignIns();
        _monitor.Publish(Result(NetworkState.Unreachable));
        _monitor.Publish(Result(NetworkState.Online));
        _monitor.Publish(Result(NetworkState.Unreachable));
        _monitor.Publish(Result(NetworkState.Online));
        Assert.Empty(signIns);
        Assert.Equal(0, _flushes);
    }

    [Fact]
    public void EachSignInCountsOnce()
    {
        var signIns = SignIns();
        _monitor.Publish(Result(NetworkState.Portal));
        _monitor.Publish(Result(NetworkState.Online));
        _monitor.Publish(Result(NetworkState.Unreachable));
        _monitor.Publish(Result(NetworkState.Online));
        Assert.Single(signIns);
    }

    [Fact]
    public void UnreachableForAWhileIsTriedAgainSoonerThanTheRecheck()
    {
        // A hotel whose portal takes a minute to answer: past the settle time, retry after as long as it's been out.
        var start = DateTimeOffset.Now;
        _monitor.Publish(new DetectionResult(NetworkState.Unreachable, null, null, "", start));
        var settled = start.AddMinutes(1);
        Assert.Equal(TimeSpan.FromSeconds(30), _monitor.NextDelay(NetworkState.Unreachable, start.AddSeconds(10)));
        Assert.Equal(TimeSpan.FromMinutes(1), _monitor.NextDelay(NetworkState.Unreachable, settled));
        Assert.Equal(TimeSpan.FromMinutes(4), _monitor.NextDelay(NetworkState.Unreachable, start.AddMinutes(4)));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Unreachable, start.AddHours(1)));

        // Anything else in between starts it over.
        _monitor.Publish(new DetectionResult(NetworkState.Online, null, null, "", settled));
        Assert.Equal(Recheck, _monitor.NextDelay(NetworkState.Unreachable, start.AddHours(1)));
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
