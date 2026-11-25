using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;

namespace StreamStudio.Overlay;

internal sealed partial class OverlayHub : IStudioEvents, IConfirmedSoundPlayback, IOverlayInfo, IOverlayFeed, IHostedService, IDisposable
{
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(50);
    private readonly IStudioStateProvider _stateProvider;
    private readonly IStudioService _studioService;
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly IStreamRuntimeInfo _runtime;
    private readonly IChatFeed _chat;
    private readonly ILiveSceneInfo? _liveScene;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OverlayHub> _logger;
    private readonly IMediaLibrary? _media;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, SocketClient> _clients = new();
    private readonly ConcurrentDictionary<string, PendingSound> _pendingSounds = new(StringComparer.Ordinal);
    private readonly List<FeedSubscription> _previewSubscribers = [];
    private readonly List<FeedSubscription> _previewAudioSubscribers = [];
    private readonly Channel<Func<CancellationToken, Task>> _work = Channel.CreateUnbounded<Func<CancellationToken, Task>>();
    private readonly HashSet<string> _endedTimers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hideQueuedTimers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ITimer> _autoHideTimers = new(StringComparer.Ordinal);
    private const string TriggerHidePrefix = "trig:";
    private readonly Dictionary<string, DateTimeOffset> _triggerShownAt = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _dispose = new();
    private readonly TimeSpan _timerWakeMargin = TimeSpan.FromMilliseconds(15);
    private int _disposed;
    private Task? _worker;
    private ITimer? _coalesceTimer;
    private ITimer? _timerWakeTimer;
    private bool _stateDirty;
    private string _token = "";
    private long _seq;
    private string _currentState = "";
    private int _obsClients;
    private int _browserClients;
    private long _nextClientOrder;

    public OverlayHub(
        IStudioStateProvider stateProvider,
        IStudioService studioService,
        ISettingsService settings,
        ISecretStore secrets,
        IStreamRuntimeInfo runtime,
        IChatFeed chat,
        TimeProvider timeProvider,
        ILogger<OverlayHub> logger,
        ILiveSceneInfo? liveScene = null,
        IMediaLibrary? media = null)
    {
        _media = media;
        _stateProvider = stateProvider;
        _studioService = studioService;
        _settings = settings;
        _secrets = secrets;
        _runtime = runtime;
        _chat = chat;
        _timeProvider = timeProvider;
        _logger = logger;
        _liveScene = liveScene;

        Port = OverlayRegistration.SelectedPort == 0 ? settings.Current.Overlay.Port : OverlayRegistration.SelectedPort;
        PortChanged = Port != settings.Current.Overlay.Port;
        _currentState = CreateStateMessage();
    }

    public string OverlayUrl => $"http://127.0.0.1:{Port}/overlay?token={Uri.EscapeDataString(_token)}";

    public int Port { get; }

    public bool PortChanged { get; private set; }

    public int ObsClientCount => Volatile.Read(ref _obsClients);

    public int BrowserClientCount => Volatile.Read(ref _browserClients);

    public string CurrentStateMessage => Volatile.Read(ref _currentState);

    public event EventHandler? Changed;

    public event EventHandler? SoundFileMissing;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            EnsureToken();
            PersistChangedPort();
            _stateProvider.Changed += OnStudioChanged;
            _runtime.Changed += OnRuntimeChanged;
            if (_liveScene is not null)
            {
                _liveScene.Changed += OnLiveSceneChanged;
            }

            _chat.MessageReceived += OnChatMessage;
            _chat.MessageDeleted += OnChatDeletion;
            MarkAlreadyEndedTimers();
            _worker = Task.Run(() => WorkLoopAsync(_dispose.Token), CancellationToken.None);
            QueueEvaluation();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The overlay could not finish starting. Some stream tools may not update.");
        }

        await Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stateProvider.Changed -= OnStudioChanged;
        _runtime.Changed -= OnRuntimeChanged;
        if (_liveScene is not null)
        {
            _liveScene.Changed -= OnLiveSceneChanged;
        }

        _chat.MessageReceived -= OnChatMessage;
        _chat.MessageDeleted -= OnChatDeletion;
        _dispose.Cancel();
        DisposeTimers();
        foreach (var client in _clients.Values)
        {
            client.Abort();
        }

        var closeTasks = _clients.Values.Select(c => c.DisposeAsync().AsTask()).ToArray();
        if (closeTasks.Length > 0)
        {
            try { await Task.WhenAll(closeTasks).WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }

        if (_worker is not null)
        {
            try { await _worker.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _dispose.Cancel(); } catch (ObjectDisposedException) { }
        _dispose.Dispose();
        DisposeTimers();
        _coalesceTimer?.Dispose();
    }

    internal Task WhenIdleAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_work.Writer.TryWrite(_ =>
        {
            completion.TrySetResult();
            return Task.CompletedTask;
        }))
        {
            completion.TrySetCanceled();
        }

        return completion.Task;
    }

    public void ResetOverlayLink()
    {
        _token = GenerateToken();
        _secrets.Set(SecretNames.OverlayToken, _token);
        foreach (var client in _clients.Values)
        {
            _ = client.CloseAsync("This overlay link was reset.");
        }

        RaiseChanged();
    }

    public bool IsTokenValid(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(_token))
        {
            return false;
        }

        var left = Encoding.UTF8.GetBytes(candidate);
        var right = Encoding.UTF8.GetBytes(_token);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    public async Task AcceptWebSocketAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var client = new SocketClient(socket, Interlocked.Increment(ref _nextClientOrder), RemoveClientAsync, _logger);
        _clients[client.Id] = client;
        client.KindChanged += OnClientKindChanged;
        client.SoundFinished += OnSoundFinished;
        await client.SendAsync(CurrentStateMessage, cancellationToken).ConfigureAwait(false);
        SendChatHistory(client, cancellationToken);
        await client.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    private void EnsureToken()
    {
        var existing = _secrets.Get(SecretNames.OverlayToken);
        if (string.IsNullOrWhiteSpace(existing))
        {
            existing = GenerateToken();
            _secrets.Set(SecretNames.OverlayToken, existing);
        }

        _token = existing;
        RaiseChanged();
    }

    private void PersistChangedPort()
    {
        if (!PortChanged)
        {
            return;
        }

        _settings.Update(s => s.Overlay.Port = Port);
        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static string GenerateToken() => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);

    private static double Clamp01(double value) => Math.Min(1, Math.Max(0, value));

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, StudioJson.Wire);

    private void DisposeTimers()
    {
        foreach (var timer in _autoHideTimers.Values)
        {
            timer.Dispose();
        }

        _autoHideTimers.Clear();
        _timerWakeTimer?.Dispose();
        _timerWakeTimer = null;
    }
}
