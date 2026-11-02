using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class LatestValueSenderTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task SendsOnlyTheNewestValueWhileOneIsBeingSent()
    {
        var ct = TestContext.Current.CancellationToken;
        var sent = new List<int>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new LatestValueSender<int>(async value =>
        {
            lock (sent) sent.Add(value);
            if (value == 1)
            {
                firstStarted.SetResult();
                await releaseFirst.Task;
            }
        });

        sender.Post(1);
        await firstStarted.Task.WaitAsync(Wait, ct);
        for (var value = 2; value <= 5; value++) sender.Post(value);
        Assert.True(sender.Busy);

        releaseFirst.SetResult();
        await sender.FlushAsync().WaitAsync(Wait, ct);

        Assert.Equal([1, 5], sent);
        Assert.False(sender.Busy);
    }

    [Fact]
    public async Task NeverSendsTwoAtOnceAndAlwaysSendsTheLastValue()
    {
        var ct = TestContext.Current.CancellationToken;
        var active = 0;
        var mostAtOnce = 0;
        var last = -1;
        var sender = new LatestValueSender<int>(async value =>
        {
            var now = Interlocked.Increment(ref active);
            InterlockedMax(ref mostAtOnce, now);
            await Task.Delay(1);
            Volatile.Write(ref last, value);
            Interlocked.Decrement(ref active);
        });

        for (var value = 0; value < 300; value++)
        {
            sender.Post(value);
            if (value % 25 == 0) await Task.Delay(2, ct);
        }

        await sender.FlushAsync().WaitAsync(Wait, ct);

        Assert.Equal(1, mostAtOnce);
        Assert.Equal(299, Volatile.Read(ref last));
    }

    [Fact]
    public async Task KeepsSendingAfterAFailedSendOrABrokenErrorHandler()
    {
        var ct = TestContext.Current.CancellationToken;
        var sent = new List<int>();
        var errors = new List<string>();
        var sender = new LatestValueSender<int>(
            value =>
            {
                if (value < 0) throw new InvalidOperationException("OBS said no");
                lock (sent) sent.Add(value);
                return Task.CompletedTask;
            },
            ex =>
            {
                lock (errors) errors.Add(ex.Message);
                throw new InvalidOperationException("The error handler broke too");
            });

        sender.Post(-1);
        await sender.FlushAsync().WaitAsync(Wait, ct);
        sender.Post(7);
        await sender.FlushAsync().WaitAsync(Wait, ct);

        Assert.Equal(["OBS said no"], errors);
        Assert.Equal([7], sent);
    }

    [Fact]
    public async Task FlushWithNothingPostedFinishesStraightAway()
    {
        var sender = new LatestValueSender<string>(_ => Task.CompletedTask);

        await sender.FlushAsync().WaitAsync(Wait, TestContext.Current.CancellationToken);

        Assert.False(sender.Busy);
        Assert.Throws<ArgumentNullException>(() => new LatestValueSender<string>(null!));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
