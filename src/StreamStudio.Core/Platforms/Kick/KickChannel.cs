using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Platforms.Kick;

internal sealed class KickChannel : IChannelPlatform, IDisposable
{
    private readonly KickAccount _account;
    private readonly ISoundKeys _live;
    private readonly ISettingsService _settings;
    private readonly ILogger<KickChannel> _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _poll;
    private ChannelStatus _status;
    private bool _started;
    private bool _disposed;
    private int _generation;

    public KickChannel(KickAccount account, ISoundKeys live, ISettingsService settings, ILogger<KickChannel> logger)
    {
        _account = account;
        _live = live;
        _settings = settings;
        _logger = logger;
        _status = new(account.Status.Connection, account.Status.Name, ViewerCount.None);
        account.Changed += OnChanged;
        live.Changed += OnChanged;
        settings.Changed += OnChanged;
    }

    public string DestinationId => DestinationSettings.KickId;
    public string Name => "Kick";
    public string ConnectRoute => "/kick";
    public int TitleMaxLength => 100;
    public ChannelStatus Status { get { lock (_gate) return _status; } }
    public event EventHandler? Changed;

    internal void Start() { lock (_gate) _started = true; Reconcile(); }
    private void OnChanged(object? sender, EventArgs e) => Reconcile();

    private void Reconcile()
    {
        CancellationTokenSource? stop = null;
        CancellationTokenSource? start = null;
        int generation = 0;
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            var account = _account.Status;
            var live = _live.State;
            var wanted = _started && account.Connection == ChannelConnection.Connected
                && (live.Live || live.InGrace)
                && (_settings.Current.Destinations?.Any(d => d.Enabled && d.Id == DestinationSettings.KickId) ?? false);
            if (wanted && _poll is null) { _poll = start = new(); generation = ++_generation; }
            if (!wanted && _poll is not null) { stop = _poll; _poll = null; _generation++; }
            var next = new ChannelStatus(account.Connection, account.Name, wanted ? _status.Viewers : ViewerCount.None);
            changed = next != _status;
            _status = next;
        }
        Cancel(stop);
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        if (start is not null) _ = PollAsync(generation, start);
    }

    private async Task PollAsync(int generation, CancellationTokenSource source)
    {
        try
        {
            while (!source.IsCancellationRequested)
            {
                ViewerCount viewers;
                try
                {
                    var info = await _account.GetChannelAsync(source.Token).ConfigureAwait(false);
                    viewers = info.IsLive ? ViewerCount.Of(info.Viewers) : ViewerCount.NotListed;
                }
                catch (KickOperationException) { viewers = ViewerCount.Unavailable; }
                bool changed;
                lock (_gate)
                {
                    if (_disposed || generation != _generation) return;
                    changed = _status.Viewers != viewers;
                    _status = _status with { Viewers = viewers };
                }
                if (changed) Changed?.Invoke(this, EventArgs.Empty);
                await Task.Delay(TimeSpan.FromMinutes(1), source.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogError("Kick viewer polling stopped unexpectedly ({ExceptionType}).", ex.GetType().Name);
            bool changed = false;
            lock (_gate)
            {
                if (generation == _generation)
                {
                    _poll = null;
                    changed = _status.Viewers != ViewerCount.Unavailable;
                    _status = _status with { Viewers = ViewerCount.Unavailable };
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
        finally { source.Dispose(); }
    }

    public async Task<TitleResult> ReadTitleAsync(CancellationToken cancellationToken = default)
    {
        try { return new TitleResult((await _account.GetChannelAsync(cancellationToken).ConfigureAwait(false)).Title); }
        catch (KickOperationException ex) { return Problem(ex); }
    }

    public async Task<TitleResult> UpdateTitleAsync(string title, CancellationToken cancellationToken = default)
    {
        var clean = TitleText.Clean(title);
        if (clean.Length == 0) return TitleResult.Failed(TitleProblem.Empty);
        if (clean.Length > TitleMaxLength) return TitleResult.Failed(TitleProblem.TooLong);
        try
        {
            await _account.UpdateTitleAsync(clean, cancellationToken).ConfigureAwait(false);
            return new TitleResult(clean);
        }
        catch (KickOperationException ex) { return Problem(ex); }
    }

    private static TitleResult Problem(KickOperationException ex) => TitleResult.Failed(ex.Problem switch
    {
        KickOperationProblem.NotConnected => TitleProblem.NotConnected,
        KickOperationProblem.SignInExpired => TitleProblem.SignInExpired,
        KickOperationProblem.Refused => TitleProblem.Refused,
        KickOperationProblem.Busy => TitleProblem.Busy,
        _ => TitleProblem.NoInternet,
    });

    public void Dispose()
    {
        CancellationTokenSource? stop;
        lock (_gate)
        {
            _disposed = true;
            _generation++;
            stop = _poll;
            _poll = null;
        }
        _account.Changed -= OnChanged;
        _live.Changed -= OnChanged;
        _settings.Changed -= OnChanged;
        Cancel(stop);
    }

    private static void Cancel(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
