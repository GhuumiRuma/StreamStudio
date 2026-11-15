using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Recording;

/// <summary>
/// Plays recordings for the picker (0.14.0): one at a time, ending the first when another starts. Which sound is playing is
/// worked out from how long the sound is (there is no "finished" signal from a plain Windows sound player), with a little
/// extra so the end of a sound is never cut short. Safe to use from any thread.
/// </summary>
public sealed class RecordingPlayer : IRecordingPlayer, IDisposable
{
    // Windows can take a moment to start a sound, so "Playing" stays on a little longer rather than ending it early.
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(300);

    private readonly IRecordingLibrary _library;
    private readonly IRecordingOutput _output;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordingPlayer> _logger;
    private readonly object _gate = new();
    private ITimer? _timer;
    private long _ticket;
    private bool _disposed;
    private volatile string? _playingId;

    public RecordingPlayer(IRecordingLibrary library, IRecordingOutput output, TimeProvider time, ILogger<RecordingPlayer> logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _output = output;
        _time = time;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public string? PlayingId => _playingId;

    public bool CanPlay(SavedRecording item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return CanPlayFormat(item.Format);
    }

    public async Task<RecordingResult> PlayAsync(string id)
    {
        try
        {
            var item = Find(id);
            if (item is null)
            {
                return RecordingResult.Failure(RecordingProblem.NotFound);
            }

            if (!CanPlayFormat(item.Format))
            {
                return RecordingResult.Failure(RecordingProblem.CannotPreview);
            }

            long ticket;
            bool stopped;
            lock (_gate)
            {
                if (_disposed)
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotPlay);
                }

                // Whatever was playing ends now, and any other Play still reading its sound finds it has been overtaken.
                ticket = ++_ticket;
                stopped = StopLocked();
            }

            if (stopped)
            {
                RaiseChanged();
            }

            var audio = await _library.ReadAudioAsync(id).ConfigureAwait(false);
            if (audio.Problem is { } problem)
            {
                return RecordingResult.Failure(problem);
            }

            if (audio.Data is null || audio.DurationMs is null)
            {
                return RecordingResult.Failure(RecordingProblem.CannotPreview);
            }

            var length = TimeSpan.FromMilliseconds(audio.DurationMs.Value);
            lock (_gate)
            {
                if (_disposed || ticket != _ticket)
                {
                    return RecordingResult.Success(item);
                }

                try
                {
                    _output.Play(audio.Data, audio.Format);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("A recording couldn't be played ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingResult.Failure(RecordingProblem.CouldNotPlay);
                }

                _playingId = item.Id;
                _timer?.Dispose();
                _timer = _time.CreateTimer(OnEnded, ticket, length + Slack, Timeout.InfiniteTimeSpan);
            }

            RaiseChanged();
            return RecordingResult.Success(item);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("A recording couldn't be played ({Problem}).", RecordingFiles.Describe(ex));
            return RecordingResult.Failure(RecordingProblem.CouldNotPlay);
        }
    }

    public void Stop()
    {
        bool stopped;
        lock (_gate)
        {
            _ticket++;
            stopped = StopLocked();
        }

        if (stopped)
        {
            RaiseChanged();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ticket++;
            StopLocked();
        }
    }

    private SavedRecording? Find(string id)
    {
        foreach (var item in _library.List())
        {
            if (string.Equals(item.Id, id, StringComparison.Ordinal))
            {
                return item;
            }
        }

        return null;
    }

    private bool CanPlayFormat(string format)
    {
        try
        {
            return _output.CanPlay(format);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Ends the sound and its timer. Returns whether a recording was playing. The caller holds the lock.</summary>
    private bool StopLocked()
    {
        var wasPlaying = _playingId is not null;
        _playingId = null;
        _timer?.Dispose();
        _timer = null;
        try
        {
            _output.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("A recording couldn't be stopped ({Problem}).", RecordingFiles.Describe(ex));
        }

        return wasPlaying;
    }

    private void OnEnded(object? state)
    {
        lock (_gate)
        {
            if (state is not long ticket || ticket != _ticket || _playingId is null)
            {
                return;
            }

            _playingId = null;
            _timer?.Dispose();
            _timer = null;
        }

        RaiseChanged();
    }

    private void RaiseChanged()
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Something listening to the recording player failed ({Problem}).", RecordingFiles.Describe(ex));
            }
        }
    }
}
