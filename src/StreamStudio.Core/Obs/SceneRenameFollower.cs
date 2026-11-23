using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Keeps texts and banners that belong to a scene attached to it when the scene is renamed, in Stream Studio or in OBS
/// while Stream Studio is connected. They're saved by scene name, so they move to the new name when OBS (or the video
/// engine) says so.
/// </summary>
internal sealed class SceneRenameFollower : IHostedService
{
    private readonly IObsConnection _connection;
    private readonly IStudioService _studio;
    private readonly ILogger<SceneRenameFollower> _logger;

    public SceneRenameFollower(IObsConnection connection, IStudioService studio, ILogger<SceneRenameFollower> logger)
    {
        _connection = connection;
        _studio = studio;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _connection.EventReceived += OnObsEvent;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _connection.EventReceived -= OnObsEvent;
        return Task.CompletedTask;
    }

    // On a background thread, one event at a time, so a scene renamed twice in a row is followed in order.
    private void OnObsEvent(object? sender, ObsEvent e)
    {
        try
        {
            var rename = HotkeyRenames.FromEvent(e);
            if (rename is not { Kind: HotkeyRenameKind.Scene })
            {
                return;
            }

            if (!SceneVisibility.IsUsed(_studio.Current, rename.OldName))
            {
                return;
            }

            _studio.Update(StudioAreas.Texts, state => SceneVisibility.RenameScene(state, rename.OldName, rename.NewName));
            _logger.LogInformation("A renamed scene kept its texts and banners.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't move texts and banners to a renamed scene");
        }
    }
}
