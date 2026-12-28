using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Tests;

/// <summary>One read for everybody who asks at once, which belongs to none of them.</summary>
public class SharedReadsTests
{
    private readonly SharedReads<int, string> reads = new();
    private readonly TaskCompletionSource<string> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationToken abandoned;
    private int started;

    private Task<string> Read(CancellationToken cancellationToken)
    {
        abandoned = cancellationToken;
        Interlocked.Increment(ref started);
        return answer.Task.WaitAsync(cancellationToken);
    }

    [Fact]
    public async Task JoinAsync_TheReaderWhoStartedItLeaving_LeavesItToTheOthers()
    {
        using var leaves = new CancellationTokenSource();
        var first = reads.JoinAsync(1, Read, leaves.Token);
        var second = reads.JoinAsync(1, Read, CancellationToken.None);

        await leaves.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        answer.SetResult("answer");

        Assert.Equal("answer", await second);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task JoinAsync_EverybodyLeaving_GivesTheReadUp_AndTheNextReaderStartsAfresh()
    {
        using var leaves = new CancellationTokenSource();
        var only = reads.JoinAsync(1, Read, leaves.Token);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 1, TimeSpan.FromSeconds(5)));

        await leaves.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only);
        Assert.True(abandoned.IsCancellationRequested);

        answer.SetResult("answer");
        Assert.Equal("answer", await reads.JoinAsync(1, Read, CancellationToken.None));
        Assert.Equal(2, started);
    }

    [Fact]
    public async Task JoinAsync_AReadThatFails_FailsForEverybody_AndIsNotKept()
    {
        var first = reads.JoinAsync(1, Read, CancellationToken.None);
        var second = reads.JoinAsync(1, Read, CancellationToken.None);
        answer.SetException(new InvalidOperationException("IGDB"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal("again", await reads.JoinAsync(1, _ => Task.FromResult("again"), CancellationToken.None));
    }

    [Fact]
    public async Task JoinAsync_AnotherKey_IsAnotherRead()
    {
        var first = reads.JoinAsync(1, Read, CancellationToken.None);
        Assert.Equal("two", await reads.JoinAsync(2, _ => Task.FromResult("two"), CancellationToken.None));
        answer.SetResult("one");
        Assert.Equal("one", await first);
    }
}
