using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// What a stream and a recording share: an <c>obs_output_t</c> and its <see cref="EncoderSet"/>, its signals raised as
/// <see cref="Changed"/>, starting it, and letting go of everything in order: the output (its signals first), then the
/// service, then the encoders. Create, start and stop on the dispatcher thread. <see cref="Changed"/> is raised on
/// libobs threads and must not block.
/// </summary>
internal abstract unsafe class ObsOutputBase : IDisposable
{
    // Every output listens to the first two; only a stream reconnects.
    private static readonly (string Signal, nint Callback)[] s_signals =
    [
        ("start", (nint)(delegate* unmanaged<nint, nint, void>)&OnStart),
        ("stop", (nint)(delegate* unmanaged<nint, nint, void>)&OnStop),
        ("reconnect", (nint)(delegate* unmanaged<nint, nint, void>)&OnReconnect),
        ("reconnect_success", (nint)(delegate* unmanaged<nint, nint, void>)&OnReconnectSuccess),
    ];

    private readonly int _signalCount;
    private GCHandle _self;
    private bool _connected;

    protected ObsOutputBase(string category, bool reconnects)
    {
        Category = category;
        Encoders = new EncoderSet(category);
        _signalCount = reconnects ? s_signals.Length : 2;
    }

    public event Action<StreamOutputEvent>? Changed;

    public bool IsActive => Output != 0 && Obs.obs_output_active(Output);

    protected string Category { get; }

    protected EncoderSet Encoders { get; }

    /// <summary>The <c>obs_output_t</c>; 0 before it's made and once it's let go of.</summary>
    protected nint Output { get; set; }

    /// <summary>Asks the output to stop; <see cref="StreamOutputEventKind.Stopped"/> follows once it has.</summary>
    public virtual void Stop(bool force = false)
    {
        if (Output == 0)
        {
            return;
        }

        if (force)
        {
            Obs.obs_output_force_stop(Output);
        }
        else
        {
            Obs.obs_output_stop(Output);
        }
    }

    public void Dispose() => Release();

    /// <summary>Gives up starting: lets go of whatever was made.</summary>
    protected bool Fail(string reason, out string? error)
    {
        error = reason;
        Release();
        return false;
    }

    /// <summary>Connects the output's signals to this object; letting go of the output disconnects them first.</summary>
    protected void ConnectSignals()
    {
        _self = GCHandle.Alloc(this);
        Wire(connect: true);
        _connected = true;
    }

    /// <summary>Starts the output. When it can't, says why (libobs's own words when it has some) and lets go of everything.</summary>
    protected bool StartOutput(string what, out string? error)
    {
        error = null;
        if (Obs.obs_output_start(Output))
        {
            return true;
        }

        var lastError = Utf8.ReadOrNull(Obs.obs_output_get_last_error(Output));
        error = string.IsNullOrWhiteSpace(lastError) ? $"The {what} couldn't start." : lastError;
        EngineLog.Current.Warn(Category, $"The {what} couldn't start: {error}");
        Release();
        return false;
    }

    /// <summary>Lets go of what the output used besides its encoders.</summary>
    protected virtual void ReleaseService()
    {
    }

    /// <summary>Keeps what this output needs from an event before it's logged and raised.</summary>
    protected virtual void Track(StreamOutputEvent e)
    {
    }

    /// <summary>An event in the log's words.</summary>
    protected abstract string Describe(StreamOutputEvent e);

    private void Release()
    {
        if (Output != 0)
        {
            if (_connected)
            {
                Wire(connect: false);
                _connected = false;
            }

            Obs.obs_output_release(Output);
            Output = 0;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        ReleaseService();
        Encoders.Release();
    }

    private void Wire(bool connect)
    {
        var handler = Obs.obs_output_get_signal_handler(Output);
        foreach (var (signal, callback) in s_signals.AsSpan(0, _signalCount))
        {
            if (connect)
            {
                Obs.signal_handler_connect(handler, signal, (delegate* unmanaged<nint, nint, void>)callback, GCHandle.ToIntPtr(_self));
            }
            else
            {
                Obs.signal_handler_disconnect(handler, signal, (delegate* unmanaged<nint, nint, void>)callback, GCHandle.ToIntPtr(_self));
            }
        }
    }

    private void Raise(StreamOutputEvent e)
    {
        Track(e);
        EngineLog.Current.Write(e.Kind == StreamOutputEventKind.Stopped && e.Code != ObsConst.OutputSuccess ? EngineLogLevel.Warning : EngineLogLevel.Info,
            Category, Describe(e));
        Changed?.Invoke(e);
    }

    [UnmanagedCallersOnly]
    private static void OnStart(nint data, nint calldata) => Run(data, calldata, "Start", static _ => new(StreamOutputEventKind.Started));

    [UnmanagedCallersOnly]
    private static void OnStop(nint data, nint calldata) => Run(data, calldata, "Stop", static cd =>
    {
        nint error = 0;
        Obs.calldata_get_string(cd, "last_error", &error);
        return new(StreamOutputEventKind.Stopped, (int)Obs.CalldataInt(cd, "code"), Utf8.ReadOrNull(error));
    });

    [UnmanagedCallersOnly]
    private static void OnReconnect(nint data, nint calldata) => Run(data, calldata, "Reconnect", static _ => new(StreamOutputEventKind.Reconnecting));

    [UnmanagedCallersOnly]
    private static void OnReconnectSuccess(nint data, nint calldata) => Run(data, calldata, "Reconnected", static _ => new(StreamOutputEventKind.Reconnected));

    /// <summary>Raises a signal's event on the output it was connected for, never letting an exception cross into libobs.</summary>
    private static void Run(nint data, nint calldata, string signal, Func<nint, StreamOutputEvent> read)
    {
        ObsOutputBase? output = null;
        try
        {
            output = data == 0 ? null : GCHandle.FromIntPtr(data).Target as ObsOutputBase;
            output?.Raise(read(calldata));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(output?.Category ?? "output", $"{signal} signal failed.", ex);
        }
    }
}
