using Microsoft.Extensions.Hosting;

namespace StreamStudio.Core.Tools;

internal sealed class ToolsStartupHostedService(ToolsManager manager) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await manager.RefreshFromDiskAsync(checkHashes: true, stoppingToken).ConfigureAwait(false);
    }
}
