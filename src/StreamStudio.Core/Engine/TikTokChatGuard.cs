using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Studio;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>
/// Keeps Twitch chat off TikTok's own picture with the built-in engine. It tells the engine where Stream Studio's chat
/// box is on the overlay page (unless she chose to show it on TikTok too), so TikTok's picture leaves that part out.
/// The engine keeps chat box pages from other sites off TikTok by itself. This also reads where those chat boxes are,
/// for the notes before she goes live.
/// </summary>
public sealed class TikTokChatGuard : ITikTokChatGuard, IHostedService, IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The engine refuses numbers outside this range.</summary>
    private const double Largest = 100_000;

    private readonly IEngineSupervisor _supervisor;
    private readonly IStudioStateProvider _studio;
    private readonly IOverlayInfo _overlay;
    private readonly ILogger<TikTokChatGuard> _logger;
    private readonly object _sync = new();
    private EngineConnection? _sentTo;
    private string? _sent;
    private SceneChatReport? _report;
    private bool _sendQueued;
    private bool _readQueued;
    private bool _working;
    private bool _disposed;

    public TikTokChatGuard(IEngineSupervisor supervisor, IStudioStateProvider studio, IOverlayInfo overlay, ILogger<TikTokChatGuard> logger)
    {
        _supervisor = supervisor;
        _studio = studio;
        _overlay = overlay;
        _logger = logger;
        _supervisor.Connected += OnConnected;
        _studio.Changed += OnStudioChanged;
    }

    public SceneChatReport? Report { get { lock (_sync) return _report; } }

    public event EventHandler? Changed;

    /// <summary>For tests: completes when the latest background work has finished.</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;

    public void Refresh() => Queue(send: false, read: true);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Queue(send: true, read: false);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _supervisor.Connected -= OnConnected;
        _studio.Changed -= OnStudioChanged;
    }

    /// <summary>
    /// What the engine is told: the overlay page's port, and where its chat box is unless chat is off or she chose to
    /// show it on TikTok too.
    /// </summary>
    internal static JsonObject Request(int overlayPort, ChatOverlaySettings chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        JsonObject? area = null;

        // Hidden or not: she can show it at any moment, and TikTok's picture takes a moment to leave it out.
        if (chat.Enabled && !chat.ShowOnTikTok)
        {
            var box = chat.Box ?? new LayoutBox();
            var rotation = double.IsFinite(box.Rotation) ? Math.IEEERemainder(box.Rotation, 360) : double.NaN;
            area = Readable(box.X, box.Y, box.Width, box.Height, rotation)
                ? Area(box.X, box.Y, box.Width, box.Height, rotation)

                // Where a box like this shows can't be known, so all of the overlay page stays off TikTok.
                : Area(0, 0, Stage.Width, Stage.Height, 0);
        }

        return new JsonObject { ["overlayPort"] = overlayPort, ["overlayChat"] = area };
    }

    /// <summary>The engine's answer to <see cref="EngineProtocol.GetTikTokChat"/>.</summary>
    internal static SceneChatReport ReadReport(JsonElement answer)
    {
        var boxes = new List<ChatBoxInScene>();
        if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("chatBoxes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && Text(item, "sceneName") is { } scene && Text(item, "sourceName") is { } source)
                {
                    boxes.Add(new ChatBoxInScene(scene, source, Flag(item, "visible"), Flag(item, "shownOnTikTok")));
                }
            }
        }

        return new SceneChatReport(boxes);
    }

    private static bool Readable(params double[] values) => values.All(value => double.IsFinite(value) && Math.Abs(value) <= Largest);

    private static JsonObject Area(double x, double y, double width, double height, double rotation) =>
        new() { ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height, ["rotation"] = rotation };

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private void Queue(bool send, bool read)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _sendQueued |= send;
            _readQueued |= read;
            if (_working)
            {
                return;
            }

            _working = true;
            Settled = Task.Run(WorkAsync);
        }
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            bool send;
            bool read;
            lock (_sync)
            {
                if (_disposed || (!_sendQueued && !_readQueued))
                {
                    _working = false;
                    return;
                }

                send = _sendQueued;
                read = _readQueued;
                _sendQueued = false;
                _readQueued = false;
            }

            try
            {
                if (send)
                {
                    await SendAsync().ConfigureAwait(false);
                }

                if (read)
                {
                    await ReadAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't keep Twitch chat off TikTok's picture.");
            }
        }
    }

    private async Task SendAsync()
    {
        if (_supervisor.Current is not { } connection)
        {
            return;
        }

        var data = Request(_overlay.Port, _studio.Current.Chat);
        var text = data.ToJsonString();
        lock (_sync)
        {
            if (ReferenceEquals(connection, _sentTo) && string.Equals(text, _sent, StringComparison.Ordinal))
            {
                return;
            }
        }

        if (await RequestAsync(connection, EngineProtocol.SetTikTokChat, data).ConfigureAwait(false) is null)
        {
            return;
        }

        lock (_sync)
        {
            _sentTo = connection;
            _sent = text;
        }
    }

    private async Task ReadAsync()
    {
        SceneChatReport? report = null;
        if (_supervisor.Current is { } connection)
        {
            if (await RequestAsync(connection, EngineProtocol.GetTikTokChat, null).ConfigureAwait(false) is not { } answer)
            {
                return;
            }

            report = ReadReport(answer);
        }

        lock (_sync)
        {
            if (_disposed || Same(report, _report))
            {
                return;
            }

            _report = report;
        }

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A chat on TikTok listener failed.");
        }
    }

    /// <returns>The engine's answer, or null when it didn't give one.</returns>
    private async Task<JsonElement?> RequestAsync(EngineConnection connection, string type, JsonObject? data)
    {
        try
        {
            return await connection.Channel.RequestAsync(type, data, RequestTimeout).ConfigureAwait(false);
        }
        catch (EngineRequestException ex) when (ex.Code == EngineStatus.NotReady)
        {
            // It's still starting: once it's ready, it says so and this runs again.
            return null;
        }
        catch (EngineRequestException ex)
        {
            _logger.LogWarning("The video engine refused a chat on TikTok request ({Type}): {Reason}", type, ex.Comment);
            return null;
        }
        catch (Exception ex) when (ex is EngineDisconnectedException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogDebug("The video engine didn't answer a chat on TikTok request ({Type}): {Reason}", type, ex.Message);
            return null;
        }
    }

    private static bool Same(SceneChatReport? a, SceneChatReport? b) =>
        a is null || b is null ? a is null && b is null : a.ChatBoxes.SequenceEqual(b.ChatBoxes);

    private void OnConnected(object? sender, EngineConnection connection)
    {
        bool read;
        lock (_sync) read = _report is not null;
        Queue(send: true, read);
    }

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is "chat" or "all")
        {
            Queue(send: true, read: false);
        }
    }
}