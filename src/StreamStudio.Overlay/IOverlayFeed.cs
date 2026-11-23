namespace StreamStudio.Overlay;

/// <summary>In-process feed used by the app preview and preview-only audio player.</summary>
public interface IOverlayFeed
{
    /// <summary>The latest state message as overlay wire JSON.</summary>
    string CurrentStateMessage { get; }

    /// <summary>Subscribes a renderer preview. It receives state, celebration and chat messages, never routed sounds.</summary>
    IDisposable SubscribePreview(Func<string, ValueTask> handler);

    /// <summary>Subscribes the app's private audio player. It receives preview-routed sound messages and stopSounds.</summary>
    IDisposable SubscribePreviewAudio(Func<string, ValueTask> handler);

    /// <summary>Adds a chat message to preview renderers only, so chat styling can be tested offline.</summary>
    void PublishSampleChat(StreamStudio.Core.Chat.ChatMessage message);

    /// <summary>A sound was asked to play but its file is gone, so nothing played. The app tells her in plain words.</summary>
    event EventHandler? SoundFileMissing;
}
