using CapPo.Core.Network;

namespace CapPo.Core.Tests;

/// <summary>The check right after a sign-in: whether Windows' DNS answers, asked a few times, with fake queries.</summary>
public sealed class WindowsDnsCheckTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task AnAnswerAtOnceIsEnough()
    {
        var asked = 0;
        Assert.True(await WindowsDnsCheck.AnswersWithinAsync(Patience, Every, () => { Interlocked.Increment(ref asked); return true; }));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task AQueryStuckFromBeforeDoesntCountAsNoAnswer()
    {
        // The first query hangs (as a query started while the portal still held the network can); a later one answers.
        using var never = new ManualResetEventSlim();
        var asked = 0;
        var answered = await WindowsDnsCheck.AnswersWithinAsync(Patience, Every, () =>
        {
            if (Interlocked.Increment(ref asked) == 1)
                never.Wait(TimeSpan.FromSeconds(5));
            return true;
        });
        never.Set();
        Assert.True(answered);
    }

    [Fact]
    public async Task ALateAnswerStillCounts()
    {
        Assert.True(await WindowsDnsCheck.AnswersWithinAsync(Patience, Every, () =>
        {
            Thread.Sleep(500);
            return true;
        }));
    }

    [Fact]
    public async Task NoAnswerFromAnyQueryIsNoAnswer()
    {
        var asked = 0;
        Assert.False(await WindowsDnsCheck.AnswersWithinAsync(Patience, Every, () => { Interlocked.Increment(ref asked); return false; }));
        Assert.Equal(3, asked);
    }
}
