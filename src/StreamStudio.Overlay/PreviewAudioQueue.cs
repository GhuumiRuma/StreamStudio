namespace StreamStudio.Overlay;

/// <summary>
/// Holds the in-app player's messages until its script has loaded, then plays them in order. Used on the renderer's
/// context only, so it takes no lock: between two awaits nothing else runs.
/// </summary>
internal sealed class PreviewAudioQueue(Func<string, ValueTask> play)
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

    /// <summary>Plays what came in early, then what came in while that played, and only then plays new messages directly.</summary>
    public async ValueTask ReadyAsync()
    {
        while (!_closed && _waiting.TryDequeue(out var message))
        {
            await play(message);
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
