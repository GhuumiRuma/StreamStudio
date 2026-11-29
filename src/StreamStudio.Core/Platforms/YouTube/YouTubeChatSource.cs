using System.Net;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Platforms.YouTube;

internal sealed class YouTubeChatSource : IChatSource, IAsyncDisposable
{
    private readonly YouTubeAccount _account;
    private readonly ILogger<YouTubeChatSource> _logger;
    private readonly object _gate = new();
    private readonly object _reconcileGate = new();
    private readonly List<Task> _tasks = [];
    private readonly Queue<string> _ids = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private CancellationTokenSource? _active;
    private string? _selected;
    private ChatConnectionState _state = ChatConnectionState.Off;
    private string? _problem;
    private bool _wanted;
    private bool _disposed;
    private int _generation;

    public YouTubeChatSource(YouTubeAccount account, ILogger<YouTubeChatSource> logger)
    {
        _account = account;
        _logger = logger;
        account.Changed += OnAccountChanged;
    }

    public ChatPlatform Platform => ChatPlatform.YouTube;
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

    private void OnAccountChanged(object? sender, EventArgs e) => Reconcile();

    private void Reconcile()
    {
        lock (_reconcileGate)
        {
            var selected = _account.Status.Connection == ChannelConnection.Connected ? _account.SelectedBroadcastId : null;
            CancellationTokenSource? previous;
            CancellationTokenSource? next = null;
            bool clear;
            int generation;
            lock (_gate)
            {
                if (_disposed) return;
                var shouldRun = _wanted && selected is not null;
                if (shouldRun && _active is not null && _selected == selected) return;
                previous = _active;
                clear = _selected is not null;
                _active = null;
                _selected = selected;
                generation = ++_generation;
                _state = !_wanted ? ChatConnectionState.Off : selected is null ? ChatConnectionState.NotSetUp : ChatConnectionState.Connecting;
                _problem = null;
                _ids.Clear();
                _seen.Clear();
                if (shouldRun) _active = next = new CancellationTokenSource();
            }
            Cancel(previous);
            if (clear) MessageDeleted?.Invoke(this, new ChatDeletion(null, null, true, Platform));
            StatusChanged?.Invoke(this, EventArgs.Empty);
            if (next is not null && selected is not null)
            {
                var task = Task.Run(() => RunAsync(selected, generation, next));
                lock (_gate)
                {
                    _tasks.RemoveAll(static task => task.IsCompleted);
                    _tasks.Add(task);
                }
            }
        }
    }

    private async Task RunAsync(string selected, int generation, CancellationTokenSource source)
    {
        var ct = source.Token;
        string? chatId = null;
        string? page = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (chatId is null)
                    {
                        var broadcasts = await _account.GetBroadcastsAsync(ct).ConfigureAwait(false);
                        var broadcast = broadcasts.FirstOrDefault(b => b.Id == selected);
                        if (broadcast is null)
                        {
                            SetState(generation, ChatConnectionState.Failed, "Choose a live or upcoming broadcast on the YouTube page.");
                            break;
                        }
                        if (!broadcast.IsLive || string.IsNullOrEmpty(broadcast.ChatId))
                        {
                            SetState(generation, ChatConnectionState.Connecting, "Waiting for YouTube chat to become available.");
                            await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
                            continue;
                        }
                        chatId = broadcast.ChatId;
                    }
                    var result = await _account.GetChatAsync(chatId, page, ct).ConfigureAwait(false);
                    page = result.NextPage;
                    SetState(generation, ChatConnectionState.Connected, null);
                    Emit(generation, result);
                    if (result.Offline)
                    {
                        SetState(generation, ChatConnectionState.Failed, "This YouTube broadcast has ended. Choose another broadcast.");
                        break;
                    }
                    await Task.Delay(result.Delay, ct).ConfigureAwait(false);
                }
                catch (YouTubeApiException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
                {
                    SetState(generation, ChatConnectionState.Failed, "YouTube couldn't provide this chat. Check the broadcast or your Google project's quota.");
                    break;
                }
                catch (YouTubeApiException)
                {
                    SetState(generation, ChatConnectionState.Reconnecting, "Couldn't reach YouTube chat. Trying again.");
                    await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    SetState(generation, ChatConnectionState.NotSetUp, "Connect YouTube and choose a broadcast.");
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogError("YouTube chat stopped unexpectedly ({ExceptionType}).", ex.GetType().Name);
            SetState(generation, ChatConnectionState.Failed, "YouTube chat couldn't start. Try again.");
        }
        finally
        {
            lock (_gate)
            {
                if (generation == _generation && ReferenceEquals(_active, source)) _active = null;
            }
            source.Dispose();
        }
    }

    private void Emit(int generation, YouTubeChatPage page)
    {
        lock (_reconcileGate)
        {
            foreach (var message in page.Messages)
            {
                lock (_gate)
                {
                    if (_disposed || generation != _generation) return;
                    if (!_seen.Add(message.Id)) continue;
                    _ids.Enqueue(message.Id);
                    if (_ids.Count > 1024) _seen.Remove(_ids.Dequeue());
                }
                MessageReceived?.Invoke(this, message);
            }
            foreach (var deletion in page.Deletions)
            {
                lock (_gate) { if (_disposed || generation != _generation) return; }
                MessageDeleted?.Invoke(this, deletion);
            }
        }
    }

    private void SetState(int generation, ChatConnectionState state, string? problem)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation || (_state == state && _problem == problem)) return;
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
            _account.Changed -= OnAccountChanged;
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
