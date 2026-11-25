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

/// <summary>
/// Studio, stream and chat events turned into messages for overlay pages, the in-app preview and client counts.
/// </summary>
internal sealed partial class OverlayHub
{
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
}
