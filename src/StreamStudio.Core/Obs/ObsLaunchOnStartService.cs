using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Opens OBS in the background (minimized to the tray) when Stream Studio starts, if the setting is on and the
/// welcome steps are done. Does nothing when OBS is already open, isn't installed, is on another computer, or Stream
/// Studio uses its built-in video engine.
/// </summary>
internal sealed class ObsLaunchOnStartService(IObsProcess process, ISettingsService settings, ILogger<ObsLaunchOnStartService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            if (!ShouldLaunch(settings.Current)) return;
            var status = process.Refresh();
            if (status.State != ObsProcessState.NotRunning) return;
            var result = await process.StartAsync(minimized: true, stoppingToken).ConfigureAwait(false);
            if (result.Ok) logger.LogInformation("Opened OBS in the background.");
            else logger.LogInformation("Didn't open OBS in the background: {Reason}", result.Message);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't open OBS in the background.");
        }
    }

    internal static bool ShouldLaunch(AppSettings settings) =>
        settings.FirstRunCompleted && settings.Obs.LaunchObsOnStart && !settings.UsesBuiltInEngine() && ObsProcessManager.IsLocalHost(settings.Obs.Host);
}
