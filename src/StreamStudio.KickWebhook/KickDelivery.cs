namespace StreamStudio.KickWebhook;

internal interface IKickDeliveryLease : IAsyncDisposable
{
    bool Sent { get; }
    Task MarkSentAsync(CancellationToken cancellationToken);
}

internal interface IKickDeliveryStore
{
    Task<IKickDeliveryLease?> AcquireAsync(string id, CancellationToken cancellationToken);
}

internal interface IKickMessageSender
{
    Task SendAsync(string body, CancellationToken cancellationToken);
}

internal sealed class KickDelivery(IKickDeliveryStore store, IKickMessageSender sender)
{
    public async Task<bool> SendAsync(string id, string body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        await using var lease = await store.AcquireAsync(id, timeout.Token);
        if (lease is null) return false;
        if (lease.Sent) return true;
        await sender.SendAsync(body, timeout.Token);
        await lease.MarkSentAsync(timeout.Token);
        return true;
    }
}
