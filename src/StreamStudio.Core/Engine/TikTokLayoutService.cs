using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>
/// Reads and changes TikTok's own picture in the built-in engine, and has the live picture show it while she arranges
/// it. Every change to it goes through here, so the picture she sees keeps up without asking the engine again.
/// </summary>
public sealed class TikTokLayoutService : ITikTokLayout, IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly IEngineSupervisor _supervisor;
    private readonly IObsStudio _studio;
    private readonly ILogger<TikTokLayoutService> _logger;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private EngineChannel? _listening;
    private string? _editing;
    private TikTokLayoutView? _view;
    private string? _problem;
    private IReadOnlyList<ObsSceneItem>? _mainItems;
    private long _nextSeq;
    private long _viewSeq;
    private int _applying;
    private bool _refreshQueued;
    private bool _refreshing;
    private EngineConnection? _previewConnection;
    private string? _previewScene;
    private bool _disposed;

    public TikTokLayoutService(IEngineSupervisor supervisor, IObsStudio studio, ILogger<TikTokLayoutService> logger)
    {
        _supervisor = supervisor;
        _studio = studio;
        _logger = logger;
        _supervisor.Connected += OnConnected;
        _studio.StateChanged += OnStudioChanged;
        if (_supervisor.Current is { } connection)
        {
            Listen(connection.Channel);
        }
    }

    public string? Editing { get { lock (_sync) return _editing; } }

    public TikTokLayoutView? View { get { lock (_sync) return _view; } }

    public string? Problem { get { lock (_sync) return _problem; } }

    public event EventHandler? Changed;

    /// <summary>For tests: completes when the latest background read has finished.</summary>
    internal Task Settled { get; private set; } = Task.CompletedTask;

    public async Task EditAsync(string? sceneName, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_disposed || string.Equals(_editing, sceneName, StringComparison.Ordinal))
            {
                return;
            }

            _editing = sceneName;
            _view = null;
            _problem = null;
            _mainItems = sceneName is null ? null : _studio.State.FindScene(sceneName)?.Items;
        }

        RaiseChanged();
        try
        {
            await SyncPreviewAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            if (sceneName is null)
            {
                // The next change, or the next engine, puts the normal picture back.
                _logger.LogWarning("Couldn't put the live picture back to normal: {Reason}", ex.Message);
            }
            else
            {
                SetProblem(sceneName, ex.Message);
            }
        }

        if (sceneName is not null)
        {
            QueueRefresh();
        }
    }

    public async Task<TikTokLayoutView?> GetAsync(string sceneName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sceneName);
        var seq = Interlocked.Increment(ref _nextSeq);
        var answer = await RequestAsync(EngineProtocol.GetTikTokLayout, new JsonObject { ["sceneName"] = sceneName }, notFoundIsNull: true, cancellationToken).ConfigureAwait(false);
        if (answer is not { } layout)
        {
            Forget(sceneName, seq);
            return null;
        }

        var view = TikTokLayoutView.FromJson(sceneName, layout, _studio.State.FindScene(sceneName));
        Store(view, seq);
        return view;
    }

    public async Task ApplyAsync(string sceneName, IReadOnlyList<TikTokItemChange> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sceneName);
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return;
        }

        var items = new JsonArray();
        foreach (var change in changes)
        {
            items.Add((JsonNode)change.ToJson());
        }

        var seq = Interlocked.Increment(ref _nextSeq);
        Interlocked.Increment(ref _applying);
        try
        {
            var answer = await RequestAsync(EngineProtocol.SetTikTokLayout, new JsonObject { ["sceneName"] = sceneName, ["items"] = items }, notFoundIsNull: false, cancellationToken).ConfigureAwait(false);
            if (answer is { } layout)
            {
                Store(TikTokLayoutView.FromJson(sceneName, layout, _studio.State.FindScene(sceneName)), seq);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _applying);
        }
    }

    public void Dispose()
    {
        EngineChannel? listening;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            listening = _listening;
            _listening = null;
        }

        _supervisor.Connected -= OnConnected;
        _studio.StateChanged -= OnStudioChanged;
        if (listening is not null)
        {
            listening.EventReceived -= OnEngineEvent;
        }
    }

    /// <returns>The engine's answer, or null for a scene that isn't there when <paramref name="notFoundIsNull"/>.</returns>
    private async Task<JsonElement?> RequestAsync(string type, JsonObject data, bool notFoundIsNull, CancellationToken cancellationToken)
    {
        var connection = _supervisor.Current ?? throw new InvalidOperationException("The video engine isn't running right now. Try again in a moment.");
        try
        {
            return await connection.Channel.RequestAsync(type, data, RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineRequestException ex) when (notFoundIsNull && ex.Code == EngineStatus.ResourceNotFound)
        {
            return null;
        }
        catch (EngineRequestException ex)
        {
            _logger.LogWarning("The video engine refused a TikTok picture request ({Type}): {Reason}", type, ex.Comment);
            throw new InvalidOperationException(ex.Code == EngineStatus.ResourceNotFound
                ? "That isn't in the scene any more. It may have just been removed."
                : "TikTok's picture couldn't be changed that way.", ex);
        }
        catch (Exception ex) when (ex is EngineDisconnectedException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogWarning("The video engine didn't answer a TikTok picture request ({Type}): {Reason}", type, ex.Message);
            throw new InvalidOperationException("The video engine didn't answer. Try again in a moment.", ex);
        }
    }

    /// <summary>Has the live picture show TikTok's picture of the scene being arranged, or the normal picture again.</summary>
    private async Task SyncPreviewAsync(CancellationToken cancellationToken)
    {
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? scene;
            lock (_sync) scene = _editing;
            if (_supervisor.Current is not { } connection)
            {
                return;
            }

            if (ReferenceEquals(connection, _previewConnection) && string.Equals(scene, _previewScene, StringComparison.Ordinal))
            {
                return;
            }

            if (scene is null && !ReferenceEquals(connection, _previewConnection))
            {
                // A new engine starts with the normal picture.
                _previewConnection = connection;
                _previewScene = null;
                return;
            }

            var data = scene is null
                ? new JsonObject { ["enabled"] = false }
                : new JsonObject { ["enabled"] = true, ["sceneName"] = scene };
            await RequestAsync(EngineProtocol.SetTikTokPreview, data, notFoundIsNull: false, cancellationToken).ConfigureAwait(false);
            _previewConnection = connection;
            _previewScene = scene;
        }
        finally
        {
            _previewGate.Release();
        }
    }

    private void Store(TikTokLayoutView view, long seq)
    {
        bool changed;
        lock (_sync)
        {
            // An older answer never replaces a newer one.
            if (_disposed || !string.Equals(_editing, view.SceneName, StringComparison.Ordinal) || seq < _viewSeq)
            {
                return;
            }

            _viewSeq = seq;
            changed = !view.SameAs(_view) || _problem is not null;
            _view = view;
            _problem = null;
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    private void Forget(string sceneName, long seq)
    {
        lock (_sync)
        {
            if (_disposed || !string.Equals(_editing, sceneName, StringComparison.Ordinal) || seq < _viewSeq)
            {
                return;
            }

            _viewSeq = seq;
            _view = null;
            _problem = "That scene isn't there any more.";
        }

        RaiseChanged();
    }

    private void SetProblem(string sceneName, string problem)
    {
        lock (_sync)
        {
            if (_disposed || !string.Equals(_editing, sceneName, StringComparison.Ordinal) || string.Equals(_problem, problem, StringComparison.Ordinal))
            {
                return;
            }

            _problem = problem;
        }

        RaiseChanged();
    }

    /// <summary>Reads the picture being arranged again, in the background. Requests made meanwhile share one read.</summary>
    private void QueueRefresh()
    {
        lock (_sync)
        {
            if (_disposed || _editing is null)
            {
                return;
            }

            _refreshQueued = true;
            if (_refreshing)
            {
                return;
            }

            _refreshing = true;
            Settled = Task.Run(RefreshLoopAsync);
        }
    }

    private async Task RefreshLoopAsync()
    {
        while (true)
        {
            string scene;
            lock (_sync)
            {
                if (_disposed || _editing is null || !_refreshQueued)
                {
                    _refreshing = false;
                    return;
                }

                _refreshQueued = false;
                scene = _editing;
            }

            try
            {
                await GetAsync(scene).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                SetProblem(scene, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't read TikTok's picture.");
                SetProblem(scene, "Couldn't read TikTok's picture. Try again in a moment.");
            }
        }
    }

    private void OnConnected(object? sender, EngineConnection connection)
    {
        Listen(connection.Channel);
        _ = Task.Run(async () =>
        {
            try
            {
                await SyncPreviewAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "Couldn't show TikTok's picture again after the video engine restarted.");
            }
        });
        QueueRefresh();
    }

    private void Listen(EngineChannel channel)
    {
        lock (_sync)
        {
            if (_disposed || ReferenceEquals(_listening, channel))
            {
                return;
            }

            if (_listening is not null)
            {
                _listening.EventReceived -= OnEngineEvent;
            }

            _listening = channel;
            channel.EventReceived += OnEngineEvent;
        }
    }

    /// <summary>On the engine's read loop: keep it quick.</summary>
    private void OnEngineEvent(string type, JsonElement data)
    {
        if (!string.Equals(type, EngineProtocol.TikTokLayoutChanged, StringComparison.Ordinal))
        {
            return;
        }

        // A change made here brings its own answer.
        if (Volatile.Read(ref _applying) > 0)
        {
            return;
        }

        var scene = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("sceneName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
        lock (_sync)
        {
            if (_editing is null || (scene is not null && !string.Equals(scene, _editing, StringComparison.Ordinal)))
            {
                return;
            }
        }

        QueueRefresh();
    }

    /// <summary>Items that follow the normal picture move with it, so a change there is read again.</summary>
    private void OnStudioChanged(object? sender, EventArgs e)
    {
        string? editing;
        IReadOnlyList<ObsSceneItem>? before;
        lock (_sync)
        {
            editing = _editing;
            before = _mainItems;
        }

        if (editing is null || _studio.State.FindScene(editing)?.Items is not { } now || (before is not null && before.SequenceEqual(now)))
        {
            return;
        }

        lock (_sync)
        {
            if (!string.Equals(_editing, editing, StringComparison.Ordinal))
            {
                return;
            }

            _mainItems = now;
        }

        QueueRefresh();
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A TikTok picture listener failed.");
        }
    }
}
