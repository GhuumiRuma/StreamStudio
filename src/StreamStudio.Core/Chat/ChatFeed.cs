using Microsoft.Extensions.Hosting;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Chat;

internal sealed class ChatFeedOptions
{
    /// <summary>How long chat stays connected after the last chat panel or Chat page stops showing it.</summary>
    public TimeSpan Linger { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Recent messages kept per platform.</summary>
    public int MessagesPerPlatform { get; set; } = 100;
}

/// <summary>
/// The merged chat feed. Each <see cref="IChatSource"/> is connected only while something shows chat: a
/// <see cref="Watch"/> lease (the chat panel, the Chat page), the on-stream chat box, or for
/// <see cref="ChatFeedOptions.Linger"/> after the last lease closes, so a quick collapse and expand doesn't reconnect.
/// </summary>
internal sealed class ChatFeed : IChatFeed, IDisposable
{
    private readonly IStudioStateProvider _studio;
    private readonly IChatSource[] _sources;
    private readonly TimeProvider _time;
    private readonly ChatFeedOptions _options;
    private readonly object _gate = new();
    private readonly object _demandGate = new();
    private readonly List<ChatMessage> _recent = [];
    private int _watchers;
    private ITimer? _linger;
    private int _lingerGeneration;
    private bool _disposed;

    public ChatFeed(IStudioStateProvider studio, IEnumerable<IChatSource> sources, TimeProvider time, ChatFeedOptions options)
    {
        _studio = studio;
        _sources = sources.ToArray();
        _time = time;
        _options = options;
        foreach (var source in _sources)
        {
            source.MessageReceived += OnSourceMessage;
            source.MessageDeleted += OnSourceDeletion;
            source.StatusChanged += OnSourceStatusChanged;
        }
        _studio.Changed += OnStudioChanged;
    }

    public IReadOnlyList<ChatMessage> Recent { get { lock (_gate) return _recent.ToArray(); } }

    public IReadOnlyList<ChatSourceStatus> Sources => _sources.Select(s => s.Status).ToArray();

    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<ChatDeletion>? MessageDeleted;
    public event EventHandler? StateChanged;

    /// <summary>True while chat is being read: something shows it, or the last viewer closed less than a minute ago.</summary>
    internal bool Wanted { get { lock (_gate) return ComputeWanted(); } }

    /// <summary>Open <see cref="Watch"/> leases (for tests).</summary>
    internal int Watchers { get { lock (_gate) return _watchers; } }

    public void Start() => UpdateDemand();

    public IDisposable Watch()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _watchers++;
            StopLinger();
        }
        UpdateDemand();
        return new Lease(this);
    }

    /// <summary>True when the on-stream chat box is on, so chat must be read for viewers.</summary>
    internal static bool OnStreamWantsChat(ChatOverlaySettings chat) => chat.Enabled && chat.Visible;

    /// <summary>The chat filters (commands, bots, blocked people). They apply in Stream Studio and on stream.</summary>
    internal static bool Accept(ChatMessage message, ChatOverlaySettings settings)
    {
        if (settings.BlockedUsers.Any(u => string.Equals(u, message.UserLogin, StringComparison.OrdinalIgnoreCase))) return false;
        if (settings.HideBots && settings.BotNames.Any(u => string.Equals(u, message.UserLogin, StringComparison.OrdinalIgnoreCase))) return false;
        if (settings.HideCommands && message.PlainText.StartsWith('!')) return false;
        return true;
    }

    private void Unwatch()
    {
        lock (_gate)
        {
            if (_disposed || _watchers == 0) return;
            _watchers--;
            if (_watchers == 0 && _options.Linger > TimeSpan.Zero)
            {
                StopLinger();
                var generation = ++_lingerGeneration;
                _linger = _time.CreateTimer(_ => EndLinger(generation), null, _options.Linger, Timeout.InfiniteTimeSpan);
            }
        }
        UpdateDemand();
    }

    private void EndLinger(int generation)
    {
        lock (_gate)
        {
            if (generation != _lingerGeneration || _linger is null) return;
            StopLinger();
        }
        UpdateDemand();
    }

    private void StopLinger()
    {
        _linger?.Dispose();
        _linger = null;
    }

    private bool ComputeWanted() => !_disposed && (_watchers > 0 || _linger is not null || OnStreamWantsChat(_studio.Current.Chat));

    private void UpdateDemand()
    {
        // One at a time, so an older answer can never undo a newer one.
        lock (_demandGate)
        {
            bool wanted;
            lock (_gate) wanted = ComputeWanted();
            foreach (var source in _sources) source.SetWanted(wanted);
        }
    }

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is StudioAreas.Chat or StudioAreas.All) UpdateDemand();
    }

    private void OnSourceMessage(object? sender, ChatMessage message)
    {
        if (!Accept(message, _studio.Current.Chat)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _recent.Add(message);
            var count = _recent.Count(m => m.Platform == message.Platform);
            while (count-- > _options.MessagesPerPlatform)
            {
                _recent.RemoveAt(_recent.FindIndex(m => m.Platform == message.Platform));
            }
        }
        MessageReceived?.Invoke(this, message);
    }

    private void OnSourceDeletion(object? sender, ChatDeletion deletion)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _recent.RemoveAll(deletion.Removes);
        }
        MessageDeleted?.Invoke(this, deletion);
    }

    private void OnSourceStatusChanged(object? sender, EventArgs e) => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopLinger();
            _recent.Clear();
        }
        _studio.Changed -= OnStudioChanged;
        foreach (var source in _sources)
        {
            source.MessageReceived -= OnSourceMessage;
            source.MessageDeleted -= OnSourceDeletion;
            source.StatusChanged -= OnSourceStatusChanged;
        }
    }

    private sealed class Lease(ChatFeed owner) : IDisposable
    {
        private int _closed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) owner.Unwatch();
        }
    }
}

internal sealed class ChatHostedService(ChatFeed feed) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        feed.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
