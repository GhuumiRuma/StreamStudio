using System.IO;
using System.Media;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Recording;

namespace StreamStudio.App.Recording;

/// <summary>
/// Plays a recording from My recordings out loud, the way the recorder window plays back a take: a Windows sound player
/// on a copy of the sound held in memory, so there is no file to tidy up afterwards. Only WAV sounds can be played here
/// (0.14.0); an MP3 or OGG can still be used, it just has no preview.
/// </summary>
internal sealed class SoundPlayerOutput(ILogger<SoundPlayerOutput> logger) : IRecordingOutput, IDisposable
{
    private readonly object _gate = new();
    private SoundPlayer? _player;
    private MemoryStream? _data;

    public bool CanPlay(string format) => string.Equals(format, "wav", StringComparison.OrdinalIgnoreCase);

    public void Play(byte[] data, string format)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!CanPlay(format))
        {
            throw new NotSupportedException("Only WAV sounds can be played here.");
        }

        lock (_gate)
        {
            StopLocked();
            var stream = new MemoryStream(data, writable: false);
            SoundPlayer? player = null;
            try
            {
                player = new SoundPlayer(stream);
                player.Play();
            }
            catch
            {
                player?.Dispose();
                stream.Dispose();
                throw;
            }

            _player = player;
            _data = stream;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopLocked();
        }
    }

    public void Dispose() => Stop();

    private void StopLocked()
    {
        var player = _player;
        var data = _data;
        _player = null;
        _data = null;
        if (player is not null)
        {
            try
            {
                // The sound has to be stopped before its memory is let go of: Windows reads it straight from there.
                player.Stop();
            }
            catch (Exception ex)
            {
                // It had already finished, or Windows has let go of it: there is nothing left to stop.
                logger.LogDebug(ex, "A sound that was playing couldn't be stopped; it had probably finished.");
            }

            player.Dispose();
        }

        data?.Dispose();
    }
}
