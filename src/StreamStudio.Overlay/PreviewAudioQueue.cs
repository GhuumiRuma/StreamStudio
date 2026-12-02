using Microsoft.JSInterop;

namespace StreamStudio.Overlay;

/// <summary>
/// Holds the in-app player's messages until its script has loaded, then plays them in order. Used on the renderer's
/// context only, so it takes no lock: between two awaits nothing else runs.
/// </summary>
internal sealed class PreviewAudioQueue(Func<string, ValueTask> play, Action<Exception>? failed = null)
{
    private readonly Queue<string> _waiting = new();
    private bool _ready;
    private bool _closed;

    public async ValueTask HandleAsync(string message)
    {
        if (_closed) return;
        if (!_ready)
        {
            _waiting.Enqueue(message);
            return;
        }

        await play(message);
    }

    /// <summary>
    /// Plays what came in early, then what came in while that played, and only then plays new messages directly. A message
    /// that can't be played is reported to <c>failed</c> and skipped, so the rest still play.
    /// </summary>
    public async ValueTask ReadyAsync()
    {
        while (!_closed && _waiting.TryDequeue(out var message))
        {
            try
            {
                await play(message);
            }
            catch (JSDisconnectedException)
            {
                Close();
                return;
            }
            catch (Exception ex)
            {
                failed?.Invoke(ex);
            }
        }

        if (!_closed) _ready = true;
    }

    /// <summary>The script didn't load or the page went away: nothing is kept or played.</summary>
    public void Close()
    {
        _closed = true;
        _waiting.Clear();
    }
}
