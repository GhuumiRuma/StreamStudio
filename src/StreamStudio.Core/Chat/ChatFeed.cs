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

    // What Recent hands out until the messages change; every chat view reads it several times a second.
    private ChatMessage[]? _snapshot;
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

    public IReadOnlyList<ChatMessage> Recent { get { lock (_gate) return _snapshot ??= [.. _recent]; } }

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
        if (Named(settings.BlockedUsers, message)) return false;
        if (settings.HideBots && Named(settings.BotNames, message)) return false;
        if (settings.HideCommands && StartsWithCommand(message)) return false;
        return true;
    }

    // YouTube's login is a channel id nobody types, so its names are matched too ("@Nightbot" matches "nightbot").
    private static bool Named(List<string> names, ChatMessage message) =>
        Lists(names, message.UserLogin)
        || (message.Platform == ChatPlatform.YouTube && Lists(names, message.DisplayName.TrimStart('@')));

    private static bool Lists(List<string> names, string login)
    {
        foreach (var name in names)
        {
            if (string.Equals(name, login, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>The same as <c>message.PlainText.StartsWith('!')</c>, without joining the whole message first.</summary>
    private static bool StartsWithCommand(ChatMessage message)
    {
        foreach (var fragment in message.Fragments)
        {
            if (!string.IsNullOrEmpty(fragment.Text)) return fragment.Text[0] == '!';
        }

        return false;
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
            var count = 0;
            foreach (var m in _recent)
            {
                if (m.Platform == message.Platform) count++;
            }

            // The oldest from the same platform go first.
            for (var i = 0; count > _options.MessagesPerPlatform && i < _recent.Count;)
            {
                if (_recent[i].Platform != message.Platform)
                {
                    i++;
                    continue;
                }

                _recent.RemoveAt(i);
                count--;
            }

            _snapshot = null;
        }
        MessageReceived?.Invoke(this, message);
    }

    private void OnSourceDeletion(object? sender, ChatDeletion deletion)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_recent.RemoveAll(deletion.Removes) > 0) _snapshot = null;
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
            _snapshot = null;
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
