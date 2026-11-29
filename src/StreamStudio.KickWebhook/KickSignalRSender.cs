using Microsoft.AspNetCore.SignalR;
using Microsoft.Azure.SignalR.Management;

namespace StreamStudio.KickWebhook;

internal sealed class KickSignalRSender(ServiceManager manager) : IKickMessageSender, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ServiceHubContext? _hub;

    public async Task SendAsync(string body, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _hub ??= await manager.CreateHubContextAsync("kickchat", cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        await _hub.Clients.All.SendCoreAsync("kickMessage", [body], cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub is not null) await _hub.DisposeAsync();
        _gate.Dispose();
    }
}
