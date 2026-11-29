using System.Net;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Platforms.YouTube;

internal sealed class YouTubeChannel : IChannelPlatform, IDisposable
{
    private readonly YouTubeAccount _account;
    private readonly ISoundKeys _live;
    private readonly ISettingsService _settings;
    private readonly ILogger<YouTubeChannel> _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _poll;
    private ChannelStatus _status;
    private bool _started;
    private bool _disposed;
    private int _generation;

    public YouTubeChannel(YouTubeAccount account, ISoundKeys live, ISettingsService settings, ILogger<YouTubeChannel> logger)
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

    public string DestinationId => DestinationSettings.YouTubeId;
    public string Name => "YouTube";
    public string ConnectRoute => "/youtube";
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
                && _account.SelectedBroadcastId is not null && (live.Live || live.InGrace)
                && (_settings.Current.Destinations?.Any(d => d.Enabled && d.Id == DestinationSettings.YouTubeId) ?? false);
            // Restart polling when account or selection changes, so an old broadcast cannot overwrite the new count.
            if (wanted && _poll is not null && !string.Equals(_polledId, _account.SelectedBroadcastId, StringComparison.Ordinal))
            {
                stop = _poll; _poll = null; _generation++;
            }
            if (wanted && _poll is null) { _poll = start = new(); _polledId = _account.SelectedBroadcastId; generation = ++_generation; }
            if (!wanted && _poll is not null) { stop = _poll; _poll = null; _generation++; }
            var target = account.Connection == ChannelConnection.Connected ? _account.SelectedBroadcastId : null;
            var next = new ChannelStatus(account.Connection, account.Name, wanted && start is null ? _status.Viewers : ViewerCount.None, target);
            changed = next != _status;
            _status = next;
        }
        Cancel(stop);
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        if (start is not null) _ = PollAsync(generation, start);
    }

    private string? _polledId;

    private async Task PollAsync(int generation, CancellationTokenSource source)
    {
        try
        {
            while (!source.IsCancellationRequested)
            {
                ViewerCount viewers;
                try
                {
                    var video = await _account.GetSelectedVideoAsync(source.Token).ConfigureAwait(false);
                    viewers = video.Viewers is { } count ? ViewerCount.Of(count) : ViewerCount.NotListed;
                }
                catch (Exception ex) when (ex is YouTubeApiException or InvalidOperationException) { viewers = ViewerCount.Unavailable; }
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
            _logger.LogError("YouTube viewer polling stopped unexpectedly ({ExceptionType}).", ex.GetType().Name);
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
        if (_account.Status.Connection != ChannelConnection.Connected) return NotConnected();
        if (_account.SelectedBroadcastId is null) return TitleResult.Failed(TitleProblem.NoBroadcast);
        try { return new TitleResult((await _account.GetSelectedVideoAsync(cancellationToken).ConfigureAwait(false)).Title); }
        catch (YouTubeApiException ex) { return Problem(ex); }
        catch (InvalidOperationException) { return TitleResult.Failed(TitleProblem.NotConnected); }
    }

    public async Task<TitleResult> UpdateTitleAsync(string title, CancellationToken cancellationToken = default)
    {
        var clean = TitleText.Clean(title);
        if (clean.Length == 0) return TitleResult.Failed(TitleProblem.Empty);
        if (clean.Length > TitleMaxLength) return TitleResult.Failed(TitleProblem.TooLong);
        if (_account.Status.Connection != ChannelConnection.Connected) return NotConnected();
        if (_account.SelectedBroadcastId is null) return TitleResult.Failed(TitleProblem.NoBroadcast);
        try
        {
            return new TitleResult(await _account.UpdateSelectedTitleAsync(clean, cancellationToken).ConfigureAwait(false));
        }
        catch (YouTubeApiException ex) { return Problem(ex); }
        catch (InvalidOperationException) { return TitleResult.Failed(TitleProblem.NotConnected); }
    }

    private TitleResult Problem(YouTubeApiException ex) => TitleResult.Failed(
        _account.Status.Connection == ChannelConnection.NeedsReconnect ? TitleProblem.SignInExpired : ex.Status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.BadRequest => TitleProblem.Refused,
            HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => TitleProblem.Busy,
            _ => TitleProblem.NoInternet,
        });

    private TitleResult NotConnected() => TitleResult.Failed(_account.Status.Connection == ChannelConnection.NeedsReconnect
        ? TitleProblem.SignInExpired : TitleProblem.NotConnected);

    public void Dispose()
    {
        CancellationTokenSource? stop;
        lock (_gate) { _disposed = true; _generation++; stop = _poll; _poll = null; }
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
