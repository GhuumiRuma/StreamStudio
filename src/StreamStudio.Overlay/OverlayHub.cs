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

internal sealed class OverlayHub : IStudioEvents, IConfirmedSoundPlayback, IOverlayInfo, IOverlayFeed, IHostedService, IDisposable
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

    // A sound whose file has gone doesn't play; she is told, not left clicking a silent tile.
    private bool FileIsMissing(string mediaId)
    {
        if (_media is null || _media.GetPath(mediaId) is { } path && File.Exists(path)) return false;
        _logger.LogWarning("A sound was asked to play but its file is missing.");
        SoundFileMissing?.Invoke(this, EventArgs.Empty);
        return true;
    }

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

    public void PlaySound(string soundId)
    {
        var sound = FindSound(soundId);
        if (sound is null || string.IsNullOrWhiteSpace(sound.MediaId) || FileIsMissing(sound.MediaId))
        {
            return;
        }

        var volume = Clamp01(sound.Volume * _stateProvider.Current.MasterVolume);
        var message = Serialize(new { type = "sound", playId = StudioIds.New(), soundId = sound.Id, mediaId = sound.MediaId, volume });
        if (_stateProvider.Current.SoundsOnStream)
        {
            BroadcastToSockets(message);
            TriggerStickers(sound.Stickers);
        }
        else
        {
            BroadcastPreviewAudio(message);
        }
    }

    public void PreviewSound(string soundId)
    {
        var sound = FindSound(soundId);
        if (sound is null || string.IsNullOrWhiteSpace(sound.MediaId) || FileIsMissing(sound.MediaId))
        {
            return;
        }

        var volume = Clamp01(sound.Volume * _stateProvider.Current.MasterVolume);
        BroadcastPreviewAudio(Serialize(new { type = "sound", playId = StudioIds.New(), soundId = sound.Id, mediaId = sound.MediaId, volume }));
    }

    public void StopAllSounds()
    {
        foreach (var pending in _pendingSounds.Values) pending.Completion.TrySetResult(false);
        var message = Serialize(new { type = "stopSounds" });
        BroadcastToSockets(message);
        BroadcastPreview(message);
        BroadcastPreviewAudio(message);
    }

    public async Task<bool> PlayAsync(string id, string mediaId, double volume, CancellationToken cancellationToken, Action? started = null)
    {
        if (!_stateProvider.Current.SoundsOnStream || !MediaIds.IsValid(mediaId) || FileIsMissing(mediaId)) return false;
        var client = _clients.Values.Where(static client => client.Obs == true).MinBy(static client => client.Order);
        if (client is null) return false;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingSound(client.Id, completion);
        if (!_pendingSounds.TryAdd(id, pending)) return false;
        try
        {
            if (!_clients.TryGetValue(client.Id, out var current) || !ReferenceEquals(current, client)) return false;
            var sent = client.TrySend(Serialize(new { type = "sound", playId = id, soundId = "reward", mediaId, volume = Clamp01(volume), confirm = true }));
            if (!sent) return false;
            started?.Invoke();
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pendingSounds.TryRemove(id, out _);
            client.TrySend(Serialize(new { type = "alertEnd", id, stopSound = true }));
        }
    }

    private void OnSoundFinished(SocketClient client, string id, bool success)
    {
        if (_pendingSounds.TryGetValue(id, out var pending) && pending.ClientId == client.Id)
            pending.Completion.TrySetResult(success);
    }

    private sealed record PendingSound(Guid ClientId, TaskCompletionSource<bool> Completion);

    public void Celebrate(string goalId)
    {
        var goal = _stateProvider.Current.Goals.FirstOrDefault(g => string.Equals(g.Id, goalId, StringComparison.Ordinal));
        if (goal is null)
        {
            return;
        }

        BroadcastCelebration(goal, routeSound: true);
    }

    /// <summary>
    /// The popup goes to the overlay page (and the in-app preview); the sound goes where <see cref="StudioState.SoundsOnStream"/>
    /// says, like a soundboard sound, under the alert's id so skipping it can stop it. Stop all sounds stops it too.
    /// </summary>
    public void ShowAlert(AlertShow alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        if (alert.ShowPopup)
        {
            var popup = Serialize(new
            {
                type = "alert",
                id = alert.Id,
                kind = alert.Kind,
                text = alert.Text,
                message = alert.Message,
                mediaId = alert.ImageMediaId,
                mediaKind = alert.ImageMediaId is null ? (MediaKind?)null : alert.ImageKind,
                box = alert.Box,
                durationMs = (long)alert.Duration.TotalMilliseconds,
            });
            BroadcastToSockets(popup);
            BroadcastPreview(popup);
        }

        if (!string.IsNullOrWhiteSpace(alert.SoundMediaId) && !FileIsMissing(alert.SoundMediaId))
        {
            var sound = Serialize(new { type = "sound", playId = alert.Id, soundId = "alert", mediaId = alert.SoundMediaId, volume = Clamp01(alert.Volume) });
            if (_stateProvider.Current.SoundsOnStream)
            {
                BroadcastToSockets(sound);
            }
            else
            {
                BroadcastPreviewAudio(sound);
            }
        }
    }

    public void EndAlert(string alertId, bool stopSound)
    {
        var message = Serialize(new { type = "alertEnd", id = alertId, stopSound });
        BroadcastToSockets(message);
        BroadcastPreview(message);
        if (stopSound)
        {
            BroadcastPreviewAudio(message);
        }
    }

    public void TriggerStickers(StickerTrigger? trigger)
    {
        if (trigger is null || trigger.IsEmpty)
        {
            return;
        }

        var copy = trigger.Clone();
        _work.Writer.TryWrite(_ =>
        {
            var now = _timeProvider.GetUtcNow();
            var updated = _studioService.Update(StudioAreas.Stickers, s => StudioActions.ShowStickerTrigger(s, copy, now));
            if (copy.HideAfterSeconds is not > 0)
            {
                return Task.CompletedTask;
            }

            var ids = new HashSet<string>(copy.StickerIds, StringComparer.Ordinal);
            if (copy.GroupId is not null && updated.StickerGroups.FirstOrDefault(g => g.Id == copy.GroupId) is { } group)
            {
                ids.UnionWith(group.StickerIds);
            }

            foreach (var id in ids.Where(id => updated.Stickers.Any(s => s.Id == id)))
            {
                _triggerShownAt[id] = now;
                // The trigger's duration replaces the sticker's own auto-hide for this showing.
                if (_autoHideTimers.Remove("s:" + id, out var normal))
                {
                    normal.Dispose();
                }

                // A fresh timer per schedule, so a stale queued callback keeps its own generation.
                if (_autoHideTimers.Remove(TriggerHidePrefix + id, out var old))
                {
                    old.Dispose();
                }

                var due = TimeSpan.FromSeconds(copy.HideAfterSeconds.Value);
                _autoHideTimers[TriggerHidePrefix + id] = _timeProvider.CreateTimer(
                    _ => _work.Writer.TryWrite(_ => { HideStickerShownByTrigger(id, now); return Task.CompletedTask; }),
                    null, due, Timeout.InfiniteTimeSpan);
            }

            return Task.CompletedTask;
        });
    }

    // Only hides a sticker if it is still the showing this timer was scheduled for (nothing re-showed it since).
    private void HideStickerShownByTrigger(string id, DateTimeOffset generation) => _studioService.Update(StudioAreas.Stickers, s =>
    {
        var item = s.Stickers.FirstOrDefault(x => x.Id == id);
        if (item is not null && item.ShownAt == generation)
        {
            item.Visible = false;
        }
    });

    public IDisposable SubscribePreview(Func<string, ValueTask> handler)
    {
        var sub = new FeedSubscription(handler, RemovePreviewSubscriber, _logger);
        lock (_gate)
        {
            _previewSubscribers.Add(sub);
        }

        _ = sub.SendAsync(CurrentStateMessage);
        if (_stateProvider.Current.Chat.Enabled)
        {
            _ = sub.SendAsync(Serialize(new { type = "chatHistory", messages = OnStreamHistory() }));
        }

        return sub;
    }

    public IDisposable SubscribePreviewAudio(Func<string, ValueTask> handler)
    {
        var sub = new FeedSubscription(handler, RemovePreviewAudioSubscriber, _logger);
        lock (_gate)
        {
            _previewAudioSubscribers.Add(sub);
        }

        return sub;
    }

    public void PublishSampleChat(ChatMessage message)
    {
        BroadcastPreview(Serialize(new { type = "chat", message }));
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

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        ScheduleStateBroadcast();
        QueueEvaluation();
    }

    private void OnRuntimeChanged(object? sender, EventArgs e) => ScheduleStateBroadcast();

    private void OnLiveSceneChanged(object? sender, EventArgs e) => ScheduleStateBroadcast();

    private void OnChatMessage(object? sender, ChatMessage message)
    {
        var chat = _stateProvider.Current.Chat;
        if (!chat.Enabled || !ChatOnStream.Shows(StreamPicture.Main, message.Platform, chat))
        {
            return;
        }

        var payload = Serialize(new { type = "chat", message });
        BroadcastToSockets(payload);
        BroadcastPreview(payload);
    }

    private void OnChatDeletion(object? sender, ChatDeletion deletion)
    {
        // Removals aren't filtered: the page removes only the messages they match, on their own platform.
        if (!_stateProvider.Current.Chat.Enabled)
        {
            return;
        }

        var payload = Serialize(new { type = "chatDelete", deletion });
        BroadcastToSockets(payload);
        BroadcastPreview(payload);
    }

    private void ScheduleStateBroadcast()
    {
        lock (_gate)
        {
            _stateDirty = true;
            _coalesceTimer ??= _timeProvider.CreateTimer(_ => FlushState(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _coalesceTimer.Change(CoalesceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void FlushState()
    {
        lock (_gate)
        {
            if (!_stateDirty)
            {
                return;
            }

            _stateDirty = false;
        }

        var message = CreateStateMessage();
        Volatile.Write(ref _currentState, message);
        BroadcastToSockets(message);
        BroadcastPreview(message);
    }

    private string CreateStateMessage()
    {
        var seq = Interlocked.Increment(ref _seq);
        return Serialize(new
        {
            type = "state",
            seq,
            serverTime = _timeProvider.GetUtcNow(),
            liveSince = _runtime.LiveSince,
            scene = _liveScene?.LiveScene,
            sceneSince = _liveScene?.Since,
            socialAccounts = SocialLinks.ForOverlay(_stateProvider.Current.Socials),
            state = _stateProvider.Current,
        });
    }

    private void QueueEvaluation()
    {
        _work.Writer.TryWrite(async ct =>
        {
            await EvaluateGoalsAsync(ct).ConfigureAwait(false);
            EvaluateAutoHide();
            await EvaluateTimersAsync(ct).ConfigureAwait(false);
        });
    }

    private void MarkAlreadyEndedTimers()
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var timer in _stateProvider.Current.Timers.Where(t => IsCountdownDone(t, now)))
        {
            _endedTimers.Add(timer.Id);
        }
    }

    private async Task WorkLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var work in _work.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try { await work(cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (Exception ex) { _logger.LogWarning(ex, "The overlay skipped one update. Try changing the item again."); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task EvaluateGoalsAsync(CancellationToken cancellationToken)
    {
        var state = _stateProvider.Current;
        foreach (var goal in state.Goals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (goal.Target > 0 && goal.CelebrateWhenReached && goal.Current >= goal.Target && !goal.Celebrated)
            {
                var goalId = goal.Id;
                var updated = _studioService.Update(StudioAreas.Goals, s =>
                {
                    var g = s.Goals.FirstOrDefault(x => x.Id == goalId);
                    if (g is not null)
                    {
                        g.Celebrated = true;
                    }
                });
                var changed = updated.Goals.FirstOrDefault(g => g.Id == goalId);
                if (changed is not null)
                {
                    BroadcastCelebration(changed, routeSound: true);
                }
            }
            else if (goal.Celebrated && goal.Current < goal.Target)
            {
                var goalId = goal.Id;
                _studioService.Update(StudioAreas.Goals, s =>
                {
                    var g = s.Goals.FirstOrDefault(x => x.Id == goalId);
                    if (g is not null)
                    {
                        g.Celebrated = false;
                    }
                });
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void BroadcastCelebration(Goal goal, bool routeSound)
    {
        var message = Serialize(new { type = "celebrate", goalId = goal.Id, title = goal.Title });
        BroadcastToSockets(message);
        BroadcastPreview(message);
        TriggerStickers(goal.CelebrationStickers);
        if (routeSound && !string.IsNullOrWhiteSpace(goal.CelebrationSoundMediaId))
        {
            var soundMessage = Serialize(new { type = "sound", playId = StudioIds.New(), soundId = goal.Id, mediaId = goal.CelebrationSoundMediaId, volume = Clamp01(_stateProvider.Current.MasterVolume) });
            if (_stateProvider.Current.SoundsOnStream)
            {
                BroadcastToSockets(soundMessage);
            }
            else
            {
                BroadcastPreviewAudio(soundMessage);
            }
        }
    }

    private void EvaluateAutoHide()
    {
        var now = _timeProvider.GetUtcNow();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sticker in _stateProvider.Current.Stickers.Where(s => s.Visible && s.AutoHideSeconds is > 0 && s.ShownAt is not null))
        {
                    if (_triggerShownAt.TryGetValue(sticker.Id, out var triggered) && triggered == sticker.ShownAt)
                    {
                        continue;
                    }

            var due = sticker.ShownAt!.Value.AddSeconds(sticker.AutoHideSeconds!.Value);
            wanted.Add("s:" + sticker.Id);
            SetAutoHideTimer("s:" + sticker.Id, due - now, () => HideSticker(sticker.Id));
        }

        foreach (var text in _stateProvider.Current.Texts.Where(t => t.Visible && t.AutoHideSeconds is > 0 && t.ShownAt is not null))
        {
            var due = text.ShownAt!.Value.AddSeconds(text.AutoHideSeconds!.Value);
            wanted.Add("t:" + text.Id);
            SetAutoHideTimer("t:" + text.Id, due - now, () => HideText(text.Id));
        }

        foreach (var key in _autoHideTimers.Keys.Where(k => !wanted.Contains(k) && !k.StartsWith("timer:", StringComparison.Ordinal) && !k.StartsWith(TriggerHidePrefix, StringComparison.Ordinal)).ToArray())
        {
            _autoHideTimers[key].Dispose();
            _autoHideTimers.Remove(key);
        }
    }

    private async Task EvaluateTimersAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var timer in _stateProvider.Current.Timers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var done = IsCountdownDone(timer, now);
            if (!done)
            {
                _endedTimers.Remove(timer.Id);
                _hideQueuedTimers.Remove(timer.Id);
                continue;
            }

            if (!_endedTimers.Contains(timer.Id) && ShouldRunTimerEndActions(timer))
            {
                _endedTimers.Add(timer.Id);
                TriggerStickers(timer.EndStickers);
                if (!string.IsNullOrWhiteSpace(timer.EndSoundMediaId))
                {
                    var message = Serialize(new { type = "sound", playId = StudioIds.New(), soundId = timer.Id, mediaId = timer.EndSoundMediaId, volume = Clamp01(_stateProvider.Current.MasterVolume) });
                    if (_stateProvider.Current.SoundsOnStream)
                    {
                        BroadcastToSockets(message);
                    }
                    else
                    {
                        BroadcastPreviewAudio(message);
                    }
                }
            }

            if (timer.HideWhenDone && timer.Visible && !_hideQueuedTimers.Contains(timer.Id))
            {
                _hideQueuedTimers.Add(timer.Id);
                SetAutoHideTimer("timer:" + timer.Id, TimeSpan.FromSeconds(5), () => HideTimer(timer.Id));
            }
        }

        RescheduleTimerWake(now);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void RescheduleTimerWake(DateTimeOffset now)
    {
        // StopAsync disposes the timers while a last evaluation may still be running.
        if (_dispose.IsCancellationRequested)
        {
            return;
        }

        var next = _stateProvider.Current.Timers
            .Select(timer => GetNextTimerEnd(timer, now))
            .Where(end => end is not null)
            .Min();

        _timerWakeTimer ??= _timeProvider.CreateTimer(_ => QueueEvaluation(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (next is null)
        {
            _timerWakeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        var due = next.Value - now + _timerWakeMargin;
        if (due < TimeSpan.Zero)
        {
            due = TimeSpan.Zero;
        }

        _timerWakeTimer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private void SetAutoHideTimer(string key, TimeSpan due, Action action)
    {
        if (due < TimeSpan.Zero)
        {
            due = TimeSpan.Zero;
        }

        if (_autoHideTimers.TryGetValue(key, out var existing))
        {
            existing.Change(due, Timeout.InfiniteTimeSpan);
            return;
        }

        _autoHideTimers[key] = _timeProvider.CreateTimer(_ => _work.Writer.TryWrite(_ => { action(); return Task.CompletedTask; }), null, due, Timeout.InfiniteTimeSpan);
    }

    private void HideSticker(string id) => _studioService.Update(StudioAreas.Stickers, s =>
    {
        var item = s.Stickers.FirstOrDefault(x => x.Id == id);
        if (item is not null)
        {
            item.Visible = false;
        }
    });

    private void HideText(string id) => _studioService.Update(StudioAreas.Texts, s =>
    {
        var item = s.Texts.FirstOrDefault(x => x.Id == id);
        if (item is not null)
        {
            item.Visible = false;
        }
    });

    private void HideTimer(string id) => _studioService.Update(StudioAreas.Timers, s =>
    {
        var item = s.Timers.FirstOrDefault(x => x.Id == id);
        if (item is not null)
        {
            item.Visible = false;
        }
    });

    private SoundItem? FindSound(string id) => _stateProvider.Current.Soundboards.SelectMany(b => b.Sounds).FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    private static bool IsCountdownDone(StreamTimer timer, DateTimeOffset now)
    {
        var remaining = GetRemaining(timer, now);
        return remaining is not null && remaining.Value <= TimeSpan.Zero;
    }

    private static DateTimeOffset? GetNextTimerEnd(StreamTimer timer, DateTimeOffset now)
    {
        var remaining = GetRemaining(timer, now);
        if (remaining is null || remaining.Value <= TimeSpan.Zero)
        {
            return null;
        }

        return timer.Kind switch
        {
            TimerKind.Countdown when timer.State == TimerRunState.Running => now + remaining.Value,
            TimerKind.CountdownTo => now + remaining.Value,
            _ => null,
        };
    }

    private static TimeSpan? GetRemaining(StreamTimer timer, DateTimeOffset now)
    {
        if (timer.Kind == TimerKind.Countdown)
        {
            var elapsed = timer.ElapsedMsBeforeRun + (timer.State == TimerRunState.Running && timer.RunningSince is not null ? Math.Max(0, (long)(now - timer.RunningSince.Value).TotalMilliseconds) : 0);
            return TimeSpan.FromMilliseconds(Math.Max(0, timer.DurationMs + timer.AddedMs - elapsed));
        }

        if (timer.Kind == TimerKind.CountdownTo && timer.TargetTime is not null)
        {
            return TimeSpan.FromMilliseconds(Math.Max(0, (long)(timer.TargetTime.Value - now).TotalMilliseconds));
        }

        return null;
    }

    private static bool ShouldRunTimerEndActions(StreamTimer timer) =>
        timer.Kind == TimerKind.CountdownTo || timer.State == TimerRunState.Running;

    private void SendChatHistory(SocketClient client, CancellationToken cancellationToken)
    {
        if (_stateProvider.Current.Chat.Enabled)
        {
            _ = client.SendAsync(Serialize(new { type = "chatHistory", messages = OnStreamHistory() }), cancellationToken);
        }
    }

    /// <summary>
    /// The chat the overlay page may show. The page is part of the main picture (Twitch's), so only chat from the
    /// platform that picture belongs to goes there: never other platforms' chat on Twitch. TikTok's own picture gets
    /// the same page, with the chat box's area kept off it by the engine (see <see cref="ChatOnStream"/>).
    /// </summary>
    private ChatMessage[] OnStreamHistory()
    {
        var chat = _stateProvider.Current.Chat;
        return _chat.Recent.Where(m => ChatOnStream.Shows(StreamPicture.Main, m.Platform, chat)).ToArray();
    }

    private void BroadcastToSockets(string message)
    {
        // Encoded once for every overlay; each one only reads the bytes.
        byte[]? bytes = null;
        foreach (var client in _clients.Values)
        {
            client.TrySend(bytes ??= Encoding.UTF8.GetBytes(message));
        }
    }

    private void BroadcastPreview(string message)
    {
        FeedSubscription[] subscribers;
        lock (_gate)
        {
            subscribers = _previewSubscribers.ToArray();
        }

        foreach (var sub in subscribers)
        {
            _ = sub.SendAsync(message);
        }
    }

    private void BroadcastPreviewAudio(string message)
    {
        FeedSubscription[] subscribers;
        lock (_gate)
        {
            subscribers = _previewAudioSubscribers.ToArray();
        }

        foreach (var sub in subscribers)
        {
            _ = sub.SendAsync(message);
        }
    }

    private void OnClientKindChanged(object? sender, EventArgs e) => RecountClients();

    private async Task RemoveClientAsync(SocketClient client)
    {
        client.KindChanged -= OnClientKindChanged;
        client.SoundFinished -= OnSoundFinished;
        _clients.TryRemove(client.Id, out _);
        foreach (var pending in _pendingSounds.Values.Where(p => p.ClientId == client.Id))
            pending.Completion.TrySetResult(false);
        await client.DisposeAsync().ConfigureAwait(false);
        RecountClients();
    }

    private void RecountClients()
    {
        var obs = _clients.Values.Count(c => c.Obs == true);
        var browsers = _clients.Values.Count(c => c.Obs == false);
        if (obs != ObsClientCount || browsers != BrowserClientCount)
        {
            Volatile.Write(ref _obsClients, obs);
            Volatile.Write(ref _browserClients, browsers);
            RaiseChanged();
        }
    }

    private void RemovePreviewSubscriber(FeedSubscription subscription)
    {
        lock (_gate)
        {
            _previewSubscribers.Remove(subscription);
        }
    }

    private void RemovePreviewAudioSubscriber(FeedSubscription subscription)
    {
        lock (_gate)
        {
            _previewAudioSubscribers.Remove(subscription);
        }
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

    private sealed class FeedSubscription(Func<string, ValueTask> handler, Action<FeedSubscription> unsubscribe, ILogger logger) : IDisposable
    {
        // One failed delivery must not silence the in-app player; only a run of failures means the page is gone.
        private const int MaxFailuresInARow = 5;
        private int _disposed;
        private int _failures;

        public async ValueTask SendAsync(string message)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                await handler(message).ConfigureAwait(false);
                Volatile.Write(ref _failures, 0);
            }
            catch (Exception ex)
            {
                var failures = Interlocked.Increment(ref _failures);
                logger.LogWarning(ex, "The in-app preview skipped one update ({Failures} in a row).", failures);
                if (failures >= MaxFailuresInARow) Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                unsubscribe(this);
            }
        }
    }

    private sealed class SocketClient(WebSocket socket, long order, Func<SocketClient, Task> remove, ILogger logger) : IAsyncDisposable
    {
        private readonly Channel<byte[]> _sendQueue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        private readonly CancellationTokenSource _cts = new();
        private readonly WebSocket _socket = socket;
        private readonly Func<SocketClient, Task> _remove = remove;
        private readonly ILogger _logger = logger;
        private readonly ScriptProblemLog _scriptProblems = new(logger);
        private Task? _sendLoop;

        public Guid Id { get; } = Guid.NewGuid();

        public long Order { get; } = order;

        public bool? Obs { get; private set; }

        public event EventHandler? KindChanged;
        public event Action<SocketClient, string, bool>? SoundFinished;

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
            _sendLoop = Task.Run(() => SendLoopAsync(linked.Token), CancellationToken.None);
            var buffer = ArrayPool<byte>.Shared.Rent(8192);
            try
            {
                while (_socket.State == WebSocketState.Open && !linked.IsCancellationRequested)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(buffer, linked.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await CloseAsync(null).ConfigureAwait(false);
                            return;
                        }

                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        HandleClientText(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (WebSocketException) { }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                _sendQueue.Writer.TryComplete();
                await _remove(this).ConfigureAwait(false);
            }
        }

        public async Task SendAsync(string message, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }

        public bool TrySend(string message) => TrySend(Encoding.UTF8.GetBytes(message));

        /// <summary>Queues a message already encoded as UTF-8; the bytes may be shared with other overlays and are never changed. False when the queue was full.</summary>
        public bool TrySend(byte[] message)
        {
            if (_sendQueue.Writer.TryWrite(message)) return true;
            _ = CloseAsync("The overlay fell behind, so Stream Studio reconnected it.");
            return false;
        }

        public async Task CloseAsync(string? reason)
        {
            try
            {
                _cts.Cancel();
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (WebSocketException) { }
            catch (ObjectDisposedException) { }
        }

        public void Abort()
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            _sendQueue.Writer.TryComplete();
            try { _socket.Abort(); } catch (ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _sendQueue.Writer.TryComplete();
            if (_sendLoop is not null)
            {
                try { await _sendLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                catch { }
            }

            _socket.Dispose();
            _cts.Dispose();
        }

        private async Task SendLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var message in _sendQueue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    await _socket.SendAsync(message, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Overlay browser disconnected.");
                await CloseAsync(null).ConfigureAwait(false);
            }
        }

        private void HandleClientText(string text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("type", out var type) && string.Equals(type.GetString(), "hello", StringComparison.OrdinalIgnoreCase))
                {
                    var obs = doc.RootElement.TryGetProperty("obs", out var obsElement) && obsElement.ValueKind == JsonValueKind.True;
                    if (Obs != obs)
                    {
                        Obs = obs;
                        KindChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
                else if (type.ValueKind == JsonValueKind.String && type.GetString() == "scriptProblem")
                {
                    _scriptProblems.TryLog(text);
                }
                else if (type.ValueKind == JsonValueKind.String && type.GetString() == "soundFinished"
                    && doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && id.GetString() is { Length: > 0 and <= 100 } soundId
                    && doc.RootElement.TryGetProperty("success", out var success)
                    && success.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    SoundFinished?.Invoke(this, soundId, success.GetBoolean());
                }
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
        }
    }
}
