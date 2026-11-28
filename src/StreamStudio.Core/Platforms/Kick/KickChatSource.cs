using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Platforms.Kick;

internal sealed class KickChatSource : IChatSource, IAsyncDisposable
{
    private const int RecentIdsLimit = 1024;
    private readonly KickChatSettings _settings;
    private readonly IKickChatTransport _transport;
    private readonly TimeProvider _time;
    private readonly ILogger<KickChatSource> _logger;
    private readonly object _gate = new();
    private readonly object _reconcileGate = new();
    private readonly Queue<string> _ids = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<Task> _tasks = [];
    private CancellationTokenSource? _active;
    private ChatConnectionState _state = ChatConnectionState.Off;
    private string? _problem;
    private bool _wanted;
    private bool _disposed;
    private int _generation;

    public KickChatSource(KickChatSettings settings, IKickChatTransport transport, TimeProvider time, ILogger<KickChatSource> logger)
    {
        _settings = settings;
        _transport = transport;
        _time = time;
        _logger = logger;
        settings.Changed += OnSettingsChanged;
    }

    public ChatPlatform Platform => ChatPlatform.Kick;
    public ChatSourceStatus Status { get { lock (_gate) return new(Platform, _state, null, _problem); } }
    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<ChatDeletion>? MessageDeleted;
    public event EventHandler? StatusChanged;

    public void SetWanted(bool wanted)
    {
        lock (_gate)
        {
            if (_disposed || _wanted == wanted) return;
            _wanted = wanted;
        }
        Reconcile();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Reconcile();

    private void Reconcile()
    {
        lock (_reconcileGate)
        {
            var credentials = _settings.Read();
            CancellationTokenSource? previous;
            CancellationTokenSource? next = null;
            int generation;
            lock (_gate)
            {
                if (_disposed) return;
                previous = _active;
                _active = null;
                generation = ++_generation;
                _state = !_wanted ? ChatConnectionState.Off
                    : credentials is null ? ChatConnectionState.NotSetUp : ChatConnectionState.Connecting;
                _problem = null;
                _ids.Clear();
                _seen.Clear();
                if (_wanted && credentials is not null) _active = next = new CancellationTokenSource();
            }

            Cancel(previous);
            if (previous is not null) MessageDeleted?.Invoke(this, new ChatDeletion(null, null, true, Platform));
            StatusChanged?.Invoke(this, EventArgs.Empty);
            if (next is not null && credentials is not null)
            {
                var task = Task.Run(() => RunAsync(credentials, generation, next));
                lock (_gate)
                {
                    _tasks.RemoveAll(static item => item.IsCompleted);
                    _tasks.Add(task);
                }
            }
        }
    }

    private async Task RunAsync(KickChatCredentials credentials, int generation, CancellationTokenSource source)
    {
        var token = source.Token;
        var backoff = TimeSpan.FromSeconds(1);
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _transport.RunAsync(credentials, () =>
                    {
                        backoff = TimeSpan.FromSeconds(1);
                        SetState(generation, ChatConnectionState.Connected, null);
                    }, value => OnMessage(generation, value), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (KickChatRejectedException)
                {
                    SetState(generation, ChatConnectionState.Failed, "Check your Kick chat pairing key.");
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or WebSocketException or IOException or JsonException
                    or InvalidOperationException or OperationCanceledException)
                {
                    _logger.LogInformation("Kick chat connection was interrupted.");
                }
                catch (Exception ex)
                {
                    _logger.LogError("Kick chat failed unexpectedly ({ExceptionType}).", ex.GetType().Name);
                    SetState(generation, ChatConnectionState.Failed, "Kick chat couldn't start. Check its connection settings.");
                    break;
                }

                if (token.IsCancellationRequested) break;
                SetState(generation, ChatConnectionState.Reconnecting, null);
                try { await Task.Delay(backoff, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
        finally
        {
            source.Dispose();
        }
    }

    private void OnMessage(int generation, string json)
    {
        var parsed = KickChatParser.Parse(json, _time);
        if (parsed is null) return;
        lock (_reconcileGate)
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation || !_seen.Add(parsed.Id)) return;
                _ids.Enqueue(parsed.Id);
                if (_ids.Count > RecentIdsLimit) _seen.Remove(_ids.Dequeue());
            }
            MessageReceived?.Invoke(this, parsed);
        }
    }

    private void SetState(int generation, ChatConnectionState state, string? problem)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            _state = state;
            _problem = problem;
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? active;
        Task[] tasks;
        lock (_reconcileGate)
        {
            _settings.Changed -= OnSettingsChanged;
            lock (_gate)
            {
                _disposed = true;
                _generation++;
                active = _active;
                _active = null;
                tasks = [.. _tasks];
            }
        }
        Cancel(active);
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static void Cancel(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
