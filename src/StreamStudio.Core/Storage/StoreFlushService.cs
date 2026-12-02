using Microsoft.Extensions.Hosting;

namespace StreamStudio.Core.Storage;

/// <summary>A store that may hold changes it hasn't written yet.</summary>
internal interface IFlushableStore
{
    /// <summary>Writes what's waiting now, and waits for a write already under way.</summary>
    Task FlushAsync();
}

/// <summary>Writes a store's waiting changes when the app stops, so quitting can't lose them.</summary>
internal sealed class StoreFlushService<TStore>(TStore store) : IHostedService
    where TStore : IFlushableStore
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => store.FlushAsync();
}
