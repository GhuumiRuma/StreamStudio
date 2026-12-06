using Microsoft.Extensions.Logging;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Platforms.Twitch;

internal sealed class TwitchStreamRecordingTitle(
    TwitchAccount account,
    TwitchApi api,
    ISettingsService settings,
    ILogger<TwitchStreamRecordingTitle> logger) : IStreamRecordingTitle
{
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);

    public async Task<string?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var twitch = settings.Current.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TwitchId);
        if (twitch is not { Enabled: true } || account.Status.Connection != ChannelConnection.Connected)
            return null;

        using var timeout = new CancellationTokenSource(ReadTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var reply = await account.CallAsync(api.GetChannelAsync, linked.Token).ConfigureAwait(false);
            if (!reply.Ok)
            {
                logger.LogDebug("The stream recording could not get a Twitch title ({Kind}).", reply.Kind);
                return null;
            }

            var title = TitleText.Clean(reply.Value?.Title);
            if (title.Length == 0)
                logger.LogDebug("The stream recording's Twitch title was empty.");
            return title.Length == 0 ? null : title;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("The Twitch title was not read in time for the stream recording.");
            return null;
        }
    }
}
