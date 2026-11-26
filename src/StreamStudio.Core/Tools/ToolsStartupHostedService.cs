using Microsoft.Extensions.Hosting;

namespace StreamStudio.Core.Tools;

internal sealed class ToolsStartupHostedService(ToolsManager manager) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = Task.Run(() => manager.RefreshFromDiskAsync(checkHashes: true, stoppingToken), CancellationToken.None);
        return Task.CompletedTask;
    }
}
