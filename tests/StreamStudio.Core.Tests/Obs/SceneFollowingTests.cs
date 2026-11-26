#pragma warning disable CS0067
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Obs;

public sealed class LiveSceneTrackerTests
{
    private static readonly DateTimeOffset Start = new(2025, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly IObsStudio _obs = DispatchProxy.Create<IObsStudio, ObsProxy>();
    private int _changes;

    private ObsProxy Obs => (ObsProxy)(object)_obs;

    [Fact]
    public async Task It_knows_no_scene_until_obs_names_one()
    {
        using var tracker = NewTracker();
        await tracker.StartAsync(TestContext.Current.CancellationToken);

        Obs.Raise();

        Assert.Null(tracker.LiveScene);
        Assert.Null(tracker.Since);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task It_follows_the_scene_viewers_see_and_notes_when_it_changed()
    {
        using var tracker = NewTracker();
        await tracker.StartAsync(TestContext.Current.CancellationToken);

        Switch("Game");
        Assert.Equal("Game", tracker.LiveScene);
        Assert.Equal(Start, tracker.Since);
        Assert.Equal(1, _changes);

        _time.Advance(TimeSpan.FromSeconds(30));
        Obs.Raise();
        Assert.Equal(Start, tracker.Since);
        Assert.Equal(1, _changes);

        Switch("Chatting");
        Assert.Equal("Chatting", tracker.LiveScene);
        Assert.Equal(Start.AddSeconds(30), tracker.Since);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public async Task It_keeps_the_last_scene_while_obs_is_away_and_coming_back_to_it_is_not_a_change()
    {
        using var tracker = NewTracker();
        await tracker.StartAsync(TestContext.Current.CancellationToken);
        Switch("Game");

        Switch(null);
        Assert.Equal("Game", tracker.LiveScene);
        Assert.Equal(1, _changes);

        _time.Advance(TimeSpan.FromMinutes(5));
        Switch("Game");
        Assert.Equal(Start, tracker.Since);
        Assert.Equal(1, _changes);

        Switch("Break");
        Assert.Equal("Break", tracker.LiveScene);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public async Task It_reads_the_scene_that_is_already_live_when_it_starts()
    {
        Obs.State = Program("Game");
        using var tracker = NewTracker();

        await tracker.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Game", tracker.LiveScene);
        Assert.Equal(Start, tracker.Since);
    }

    [Fact]
    public async Task It_stops_listening_when_stopped()
    {
        using var tracker = NewTracker();
        await tracker.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(Obs.HasListeners);

        await tracker.StopAsync(TestContext.Current.CancellationToken);
        Switch("Game");

        Assert.False(Obs.HasListeners);
        Assert.Null(tracker.LiveScene);
    }

    [Fact]
    public async Task Starting_does_not_fail_when_the_scenes_cannot_be_reached()
    {
        using var tracker = new LiveSceneTracker(() => throw new InvalidOperationException("not ready"), _time, NullLogger<LiveSceneTracker>.Instance);

        await tracker.StartAsync(TestContext.Current.CancellationToken);

        Assert.Null(tracker.LiveScene);
    }

    [Fact]
    public async Task A_listener_that_throws_reaches_whoever_reported_the_scene_after_it_was_noted()
    {
        using var tracker = new LiveSceneTracker(() => _obs, _time, NullLogger<LiveSceneTracker>.Instance);
        await tracker.StartAsync(TestContext.Current.CancellationToken);
        tracker.Changed += (sender, _) =>
        {
            Assert.Same(tracker, sender);
            throw new InvalidOperationException("The page broke.");
        };

        Obs.State = Program("Game");
        Assert.Throws<InvalidOperationException>(Obs.Raise);

        Assert.Equal("Game", tracker.LiveScene);
        Assert.Equal(Start, tracker.Since);
    }

    private LiveSceneTracker NewTracker()
    {
        var tracker = new LiveSceneTracker(() => _obs, _time, NullLogger<LiveSceneTracker>.Instance);
        tracker.Changed += (_, _) => _changes++;
        return tracker;
    }

    private void Switch(string? program)
    {
        Obs.State = Program(program);
        Obs.Raise();
    }

    private static ObsStudioState Program(string? scene) =>
        ObsStudioState.Disconnected("Stream Studio overlay") with { Connected = scene is not null, ProgramScene = scene };

    /// <summary>OBS's scenes. Only the state and its change event exist; everything else throws.</summary>
    public class ObsProxy : DispatchProxy
    {
        private readonly object _lock = new();
        private ObsStudioState _state = ObsStudioState.Disconnected("Stream Studio overlay");
        private EventHandler? _stateChanged;

        public ObsStudioState State
        {
            get { lock (_lock) return _state; }
            set { lock (_lock) _state = value; }
        }

        public bool HasListeners { get { lock (_lock) return _stateChanged is not null; } }

        public void Raise()
        {
            EventHandler? handler;
            lock (_lock) handler = _stateChanged;
            handler?.Invoke(this, EventArgs.Empty);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_State":
                    return State;
                case "add_StateChanged":
                    lock (_lock) _stateChanged += (EventHandler?)args![0];
                    return null;
                case "remove_StateChanged":
                    lock (_lock) _stateChanged -= (EventHandler?)args![0];
                    return null;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}

public sealed class SceneRenameFollowerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-rename-" + Guid.NewGuid().ToString("N"));
    private readonly StudioService _studio;
    private readonly FakeConnection _connection = new();

    public SceneRenameFollowerTests()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        _studio = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        _studio.Update(StudioAreas.Texts, state =>
        {
            state.Texts.Add(new TextItem { Id = "game", Scenes = ["Game", "Break"] });
            state.Texts.Add(new TextItem { Id = "chat", Scenes = ["Chatting"] });
            state.Texts.Add(new TextItem { Id = "all" });
        });
    }

    public void Dispose()
    {
        _studio.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task A_scene_renamed_in_obs_keeps_its_texts()
    {
        await StartAsync(_studio);

        _connection.Emit("SceneNameChanged", new { oldSceneName = "Game", sceneName = "Playing" });

        Assert.Equal(["Playing", "Break"], Text("game").Scenes);
        Assert.Equal(["Chatting"], Text("chat").Scenes);
        Assert.Null(Text("all").Scenes);
    }

    [Fact]
    public async Task Other_renames_and_scenes_no_text_belongs_to_change_nothing()
    {
        await StartAsync(_studio);
        var before = _studio.Current;

        _connection.Emit("InputNameChanged", new { oldInputName = "Game", inputName = "Playing" });
        _connection.Emit("SceneNameChanged", new { oldSceneName = "Unused", sceneName = "Playing" });
        _connection.Emit("CurrentProgramSceneChanged", new { sceneName = "Game" });

        Assert.Same(before, _studio.Current);
    }

    [Fact]
    public async Task It_stops_following_renames_when_stopped()
    {
        var follower = await StartAsync(_studio);

        await follower.StopAsync(TestContext.Current.CancellationToken);
        _connection.Emit("SceneNameChanged", new { oldSceneName = "Game", sceneName = "Playing" });

        Assert.False(_connection.HasListeners);
        Assert.Equal(["Game", "Break"], Text("game").Scenes);
    }

    [Fact]
    public async Task A_rename_that_cannot_be_saved_does_not_break_the_obs_connection()
    {
        await StartAsync(new InMemoryStudio(new StudioState { Texts = [new TextItem { Scenes = ["Game"] }] }) { Fail = true });

        _connection.Emit("SceneNameChanged", new { oldSceneName = "Game", sceneName = "Playing" });
    }

    private async Task<SceneRenameFollower> StartAsync(IStudioService studio)
    {
        var follower = new SceneRenameFollower(_connection, studio, NullLogger<SceneRenameFollower>.Instance);
        await follower.StartAsync(TestContext.Current.CancellationToken);
        return follower;
    }

    private TextItem Text(string id) => _studio.Current.Texts.Single(t => t.Id == id);

    private sealed class FakeConnection : IObsConnection
    {
        public bool IsConnected => true;
        public ObsCapabilities Capabilities => ObsCapabilities.None;
        public bool HasListeners => EventReceived is not null;
        public event EventHandler<ObsEvent>? EventReceived;
        public event EventHandler? Connected;
        public event EventHandler? Disconnected;
        public Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IDisposable LeaseEvents(int eventSubscriptions) => throw new NotSupportedException();
        public Task ConnectQuietlyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Emit(string type, object data) => EventReceived?.Invoke(this, new ObsEvent(type, JsonSerializer.SerializeToElement(data)));
    }
}
