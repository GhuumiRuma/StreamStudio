using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

/// <summary>
/// TikTok's own picture. With the built-in engine, the engine makes the vertical picture from her TikTok layout and
/// sends it to the relay next to the normal one, and TikTok gets it as it is. It takes the encoder the relay's
/// re-encode used before, so it adds none. If it can't start, TikTok gets the middle of the normal picture, as
/// before.
/// </summary>
internal sealed partial class RelayEngine
{
    /// <summary>How long the engine's picture may take to reach the relay after it's asked for.</summary>
    internal static readonly TimeSpan VerticalPictureStartWait = TimeSpan.FromSeconds(10);

    /// <summary>How often a stream asks the engine for its picture (the first time, then after it stopped) before giving up.</summary>
    internal const int MaxVerticalPictureAsks = 3;

    private readonly SemaphoreSlim _pictureGate = new(1, 1);

    // Guarded by _pictureGate (StartDestinationAsync only peeks at _pictureOff); reset for each stream.
    private bool _pictureOff;
    private int _pictureAsks;
    private bool _pictureMaybeOn;

    /// <summary>Where the built-in engine sends TikTok's own picture on the local relay. A secret, like <see cref="ObsStreamKey"/>.</summary>
    internal string VerticalStreamKey => MediaMtxConfig.VerticalPath + "?user=publisher&pass=" + EnsurePublishKey();

    /// <summary>
    /// What the built-in engine should send as TikTok's own picture, or null when the relay re-encodes the middle of
    /// the normal picture instead: with her own OBS, without a vertical (middle) destination that's ready to go, or
    /// when the vertical encoder is set to Intel or AMD, which the engine doesn't use. It's never better than Twitch's
    /// picture: at most 60 frames a second (the most TikTok's LIVE Studio offers) and never more than Twitch has, and the Light
    /// size while Twitch's picture is below 1080p.
    /// </summary>
    internal VerticalPicturePlan? PlanVerticalPicture()
    {
        var settings = _settings.Current;
        if (!settings.UsesBuiltInEngine() || _verticalLink?.Engine is null)
        {
            return null;
        }

        var encoder = settings.Relay.Encoder switch
        {
            EncoderPreference.Auto => "auto",
            EncoderPreference.Nvenc => "nvenc",
            EncoderPreference.X264 => "x264",
            _ => null,
        };
        if (encoder is null || !settings.Destinations.Any(UsesVerticalPicture))
        {
            return null;
        }

        var best = settings.Relay.VerticalPreset == VerticalPreset.Best;
        var fullSize = best && !FfmpegArgs.IsBelow1080p(Status.Ingest);
        return new VerticalPicturePlan(
            VerticalStreamKey,
            fullSize ? 1080 : 720,
            fullSize ? 1920 : 1280,
            FfmpegArgs.VerticalBitrateKbps(settings.Relay),
            best ? VerticalPicturePlan.TikTokMaxFps : 30,
            encoder);
    }

    private bool UsesVerticalPicture(DestinationSettings destination) =>
        destination.Enabled
        && destination.Mode == DestinationMode.Vertical
        && !string.IsNullOrWhiteSpace(destination.ServerUrl)
        && !string.IsNullOrWhiteSpace(_secrets.Get(SecretNames.DestinationKey(destination.Id)));

    /// <summary>
    /// A new stream: the picture gets a fresh chance. The engine may still remember an earlier one, so it counts as
    /// maybe on until it's known to be unused.
    /// </summary>
    private async Task BeginVerticalPictureStreamAsync(CancellationToken cancellationToken)
    {
        await _pictureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _pictureOff = false;
            _pictureAsks = 0;
            _pictureMaybeOn = _settings.Current.UsesBuiltInEngine() && _verticalLink?.Engine is not null;
        }
        finally
        {
            _pictureGate.Release();
        }
    }

    /// <summary>After her changes are applied mid-stream: the picture is asked for again with the new settings.</summary>
    private async Task RetryVerticalPictureAsync(CancellationToken cancellationToken)
    {
        await _pictureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _pictureOff = false;
            _pictureAsks = 0;
        }
        finally
        {
            _pictureGate.Release();
        }
    }

    /// <summary>
    /// Makes sure the engine is sending TikTok's own picture, asking for it when needed and waiting until it reaches
    /// the relay. False means it isn't coming.
    /// </summary>
    private async Task<bool> EnsureVerticalPictureAsync(CancellationToken cancellationToken)
    {
        await _pictureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pictureOff || _config is not { } config || _apiPass is not { } apiPass)
            {
                return false;
            }

            // Asked once already this stream: if it's arriving, it's the one she wants. (Before that, it may be one
            // the engine remembered from an earlier stream, so it's asked for anyway.)
            if (_pictureAsks > 0 && await IsVerticalPictureArrivingAsync(config, apiPass, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            if (_pictureAsks >= MaxVerticalPictureAsks || PlanVerticalPicture() is not { } plan || _verticalLink?.Engine is not { } engine)
            {
                return false;
            }

            _pictureAsks++;
            _pictureMaybeOn = true;
            if (!await engine.StartAsync(plan, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            var deadline = _time.GetUtcNow() + VerticalPictureStartWait;
            while (true)
            {
                if (await IsVerticalPictureArrivingAsync(config, apiPass, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }

                if (_time.GetUtcNow() >= deadline)
                {
                    _logger.LogWarning("TikTok's own picture didn't reach the relay within {Seconds} seconds.", VerticalPictureStartWait.TotalSeconds);
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), _time, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _pictureGate.Release();
        }
    }

    private async Task<bool> IsVerticalPictureArrivingAsync(MediaMtxConfigDocument config, string apiPass, CancellationToken cancellationToken)
    {
        try
        {
            return await _mediaMtxApi.GetPathAsync(config, apiPass, MediaMtxConfig.VerticalPath, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>
    /// The picture didn't come: for the rest of this stream every vertical destination re-encodes the middle of the
    /// normal picture. The engine stops its picture first, so the re-encodes never run next to it.
    /// </summary>
    private async Task GiveUpVerticalPictureAsync()
    {
        await _pictureGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_pictureOff)
            {
                return;
            }

            _pictureOff = true;
            _logger.LogWarning("TikTok's own picture didn't start, so TikTok gets the middle of the normal picture for the rest of this stream.");
            await StopVerticalPictureCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _pictureGate.Release();
        }
    }

    /// <summary>Stops the engine's picture once nothing forwards it any more, so it doesn't keep an encoder busy.</summary>
    private async Task StopVerticalPictureIfUnusedAsync()
    {
        bool inUse;
        lock (_gate)
        {
            inUse = _supervisors.Values.Any(static s => s.UsesPicture);
        }

        if (!inUse)
        {
            await StopVerticalPictureAsync().ConfigureAwait(false);
        }
    }

    private async Task StopVerticalPictureAsync()
    {
        await _pictureGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopVerticalPictureCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _pictureGate.Release();
        }
    }

    private async Task StopVerticalPictureCoreAsync()
    {
        if (!_pictureMaybeOn)
        {
            return;
        }

        _pictureMaybeOn = false;
        if (_verticalLink?.Engine is { } engine)
        {
            await engine.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The re-encode a vertical destination uses when TikTok's own picture isn't coming, as before 0.5.</summary>
    private async Task<FfmpegDestinationPlan> BuildVerticalReencodePlanAsync(DestinationSettingsSnapshot snapshot, string targetUrl, CancellationToken cancellationToken)
    {
        var encoder = (await DetectVerticalEncoderAsync(cancellationToken).ConfigureAwait(false)).Encoder;
        var destination = new DestinationSettings { Id = snapshot.Id, DisplayName = snapshot.DisplayName, Kind = snapshot.Kind, Mode = snapshot.Mode };
        return FfmpegArgs.Build(_config!.ReaderUrl, destination, targetUrl, _settings.Current.Relay, encoder, Status.Ingest);
    }
}
