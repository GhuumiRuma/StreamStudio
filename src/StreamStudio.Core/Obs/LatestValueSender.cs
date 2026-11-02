namespace StreamStudio.Core.Obs;

/// <summary>
/// Sends only the newest value: at most one send is in flight, and values posted meanwhile replace each other so
/// only the latest is sent next. Sliders and dragging use it so OBS never gets a flood of requests.
/// </summary>
public sealed class LatestValueSender<T>
{
    private readonly Func<T, Task> _send;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private T _pending = default!;
    private bool _hasPending;
    private bool _running;
    private Task _pump = Task.CompletedTask;

    /// <param name="send">Sends one value. Never called concurrently.</param>
    /// <param name="onError">Called (on a background thread) when a send fails. Later values are still sent.</param>
    public LatestValueSender(Func<T, Task> send, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
        _onError = onError;
    }

    /// <summary>True while a value is being sent or waiting to be sent.</summary>
    public bool Busy
    {
        get
        {
            lock (_gate) return _running;
        }
    }

    /// <summary>Queues a value and returns straight away. Replaces any value that hasn't been sent yet.</summary>
    public void Post(T value)
    {
        lock (_gate)
        {
            _pending = value;
            _hasPending = true;
            if (_running) return;
            _running = true;
            _pump = Task.Run(PumpAsync);
        }
    }

    /// <summary>Waits until everything posted so far has been sent (or has failed).</summary>
    public Task FlushAsync()
    {
        lock (_gate) return _pump;
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            T value;
            lock (_gate)
            {
                if (!_hasPending)
                {
                    _running = false;
                    return;
                }

                value = _pending;
                _pending = default!;
                _hasPending = false;
            }

            try
            {
                await _send(value).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    _onError?.Invoke(ex);
                }
                catch
                {
                    // An error handler must never stop later values from being sent.
                }
            }
        }
    }
}
