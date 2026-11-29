using StreamStudio.KickWebhook;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickDeliveryTests
{
    [Fact]
    public async Task Repeated_delivery_is_forwarded_only_once()
    {
        var store = new Store();
        var sender = new Sender();
        var delivery = new KickDelivery(store, sender);

        Assert.True(await delivery.SendAsync("event", "message", CancellationToken.None));
        Assert.True(await delivery.SendAsync("event", "message", CancellationToken.None));
        Assert.Equal(1, sender.Count);
    }

    [Fact]
    public async Task A_failed_send_remains_retryable()
    {
        var store = new Store();
        var sender = new Sender { Fail = true };
        var delivery = new KickDelivery(store, sender);

        await Assert.ThrowsAsync<HttpRequestException>(() => delivery.SendAsync("event", "message", CancellationToken.None));
        sender.Fail = false;
        Assert.True(await delivery.SendAsync("event", "message", CancellationToken.None));
        Assert.Equal(2, sender.Count);
    }

    [Fact]
    public async Task A_concurrent_duplicate_is_not_acknowledged_until_the_first_finishes()
    {
        var store = new Store();
        var sender = new Sender { Wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var delivery = new KickDelivery(store, sender);
        var first = delivery.SendAsync("event", "message", CancellationToken.None);
        await sender.Started.Task;

        Assert.False(await delivery.SendAsync("event", "message", CancellationToken.None));
        sender.Wait.SetResult();
        Assert.True(await first);
        Assert.True(await delivery.SendAsync("event", "message", CancellationToken.None));
        Assert.Equal(1, sender.Count);
    }

    private sealed class Sender : IKickMessageSender
    {
        public int Count { get; private set; }
        public bool Fail { get; set; }
        public TaskCompletionSource? Wait { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SendAsync(string body, CancellationToken cancellationToken)
        {
            Count++;
            Started.TrySetResult();
            if (Wait is not null) await Wait.Task.WaitAsync(cancellationToken);
            if (Fail) throw new HttpRequestException("Failed.");
        }
    }

    private sealed class Store : IKickDeliveryStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, bool> _sent = [];
        private readonly HashSet<string> _locked = [];

        public Task<IKickDeliveryLease?> AcquireAsync(string id, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (!_locked.Add(id)) return Task.FromResult<IKickDeliveryLease?>(null);
                return Task.FromResult<IKickDeliveryLease?>(new Lease(this, id, _sent.GetValueOrDefault(id)));
            }
        }

        private sealed class Lease(Store store, string id, bool sent) : IKickDeliveryLease
        {
            public bool Sent => sent;

            public Task MarkSentAsync(CancellationToken cancellationToken)
            {
                lock (store._gate) store._sent[id] = true;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                lock (store._gate) store._locked.Remove(id);
                return ValueTask.CompletedTask;
            }
        }
    }
}
