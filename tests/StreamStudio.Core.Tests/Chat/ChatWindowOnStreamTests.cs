using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Chat;

[Collection("ObsStudioService static timing")]
public sealed class ChatWindowOnStreamTests : IDisposable
{
    // Made-up screens, named the two ways Windows names them: a device path, then a short name.
    private const string MainPath = @"\\?\DISPLAY#AAA0001#5&1a2b3c4d&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string MainName = @"\\.\DISPLAY1";
    private const string TopPath = @"\\?\DISPLAY#BBB0002#5&1a2b3c4d&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string TopName = @"\\.\DISPLAY2";

    private static readonly ChatWindowScreen Main = new(false, [MainPath, MainName]);
    private static readonly ChatWindowScreen Top = new(false, [TopPath, TopName]);
    private static int s_nextItemId;

    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;
    private readonly TimeSpan _oldLookTimeout = ChatWindowOnStream.LookTimeout;

    public ChatWindowOnStreamTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
        ChatWindowOnStream.LookTimeout = _oldLookTimeout;
    }

    [Theory]
    [InlineData(MainPath, true)]
    [InlineData(MainName, true)]
    [InlineData(@"\\?\display#aaa0001#5&1A2B3C4D&0&uid4352#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}", true)]
    [InlineData(TopPath, false)]
    [InlineData(TopName, false)]
    [InlineData("DUMMY", false)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    public void A_display_capture_shows_the_screen_it_was_set_to(string? monitorId, bool shows) =>
        Assert.Equal(shows, ChatWindowOnStream.ShowsScreen(monitorId, Main.ScreenIds));

    [Fact]
    public void When_windows_cant_name_the_screen_any_display_capture_with_a_screen_might_show_it()
    {
        Assert.True(ChatWindowOnStream.ShowsScreen(TopPath, []));
        Assert.False(ChatWindowOnStream.ShowsScreen("DUMMY", []));
    }

    [Fact]
    public void Only_display_captures_that_can_show_count()
    {
        var state = State(
            [
                Scene("Gaming", Item("Screen", ObsSourceKind.Screen), Item("Game", ObsSourceKind.Game), Item("Hidden screen", ObsSourceKind.Screen, enabled: false), Item("Game window", ObsSourceKind.Window)),
                Scene("BRB", Item("Screen", ObsSourceKind.Screen), Item("Draft screen", ObsSourceKind.Screen), Item("Hidden group", ObsSourceKind.Group, enabled: false, isGroup: true)),
            ],
            [
                Input("Screen", ObsSourceKind.Screen), Input("Game", ObsSourceKind.Game), Input("Hidden screen", ObsSourceKind.Screen),
                Input("Game window", ObsSourceKind.Window), Input("Draft screen", ObsSourceKind.Screen),
                Input("A grouped screen", ObsSourceKind.Screen), Input("A spare camera", ObsSourceKind.Camera),
            ],
            drafts: ["Draft screen"]);

        // A screen inside a group isn't listed in any scene, so whether it shows can't be told: it counts.
        Assert.Equal(["A grouped screen", "Screen"], ChatWindowOnStream.ScreenCaptures(state));
    }

    [Fact]
    public void While_a_group_is_turned_on_any_display_capture_might_be_inside_it()
    {
        var state = State(
            [
                Scene("Gaming", Item("Hidden screen", ObsSourceKind.Screen, enabled: false), Item("Game", ObsSourceKind.Game)),
                Scene("BRB", Item("Group", ObsSourceKind.Group, isGroup: true), Item("Draft screen", ObsSourceKind.Screen)),
            ],
            [Input("Hidden screen", ObsSourceKind.Screen), Input("Game", ObsSourceKind.Game), Input("Draft screen", ObsSourceKind.Screen)],
            drafts: ["Draft screen"]);

        // It's off where it's listed, but it might also be inside the group, turned on.
        Assert.Equal(["Hidden screen"], ChatWindowOnStream.ScreenCaptures(state));
    }

    [Fact]
    public void Nothing_counts_while_stream_studio_isnt_connected()
    {
        var state = State([Scene("Gaming", Item("Screen", ObsSourceKind.Screen))], [Input("Screen", ObsSourceKind.Screen)]) with { Connected = false };

        Assert.Empty(ChatWindowOnStream.ScreenCaptures(state));
    }

    [Fact]
    public async Task Viewers_see_the_window_only_while_its_open_on_the_screen_a_scene_shows()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var window = new FakeChatWindow(null);
        using var onStream = new ChatWindowOnStream(window, studio, NullLogger<ChatWindowOnStream>.Instance);
        var changes = 0;
        onStream.Changed += (_, _) => Interlocked.Increment(ref changes);
        Assert.False(onStream.ViewersCanSee);

        window.Show(Main);
        await EventuallyAsync(() => onStream.ViewersCanSee && Volatile.Read(ref changes) == 1);

        window.Show(Top);
        await EventuallyAsync(() => !onStream.ViewersCanSee && Volatile.Read(ref changes) == 2);

        window.Show(Main);
        await EventuallyAsync(() => onStream.ViewersCanSee && Volatile.Read(ref changes) == 3);

        // Closing settles at once, on the closing thread.
        window.Close();
        Assert.False(onStream.ViewersCanSee);
        Assert.Equal(4, Volatile.Read(ref changes));
    }

    [Fact]
    public async Task Viewers_never_see_it_while_windows_keeps_it_out_of_screen_captures()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainName }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var window = new FakeChatWindow(Main);
        using var onStream = new ChatWindowOnStream(window, studio, NullLogger<ChatWindowOnStream>.Instance);
        await EventuallyAsync(() => onStream.ViewersCanSee);
        server.ClearRequests();

        window.Show(Main with { KeptOut = true });

        Assert.False(onStream.ViewersCanSee);
        onStream.Recheck();
        Assert.False(onStream.ViewersCanSee);
        Assert.Empty(server.Payloads("GetInputSettings"));
    }

    [Fact]
    public async Task A_display_capture_set_to_no_screen_doesnt_count_and_a_recheck_notices_the_change()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var window = new FakeChatWindow(Main);
        using var onStream = new ChatWindowOnStream(window, studio, NullLogger<ChatWindowOnStream>.Instance);
        await EventuallyAsync(() => onStream.ViewersCanSee);

        server.SetInputSettingQuietly("Screen", "monitor_id", "DUMMY");
        onStream.Recheck();
        await EventuallyAsync(() => !onStream.ViewersCanSee);

        server.SetInputSettingQuietly("Screen", "monitor_id", MainName);
        onStream.Recheck();
        await EventuallyAsync(() => onStream.ViewersCanSee);
    }

    [Fact]
    public async Task A_display_capture_with_no_saved_screen_counts_as_showing_it()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject(), "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var onStream = new ChatWindowOnStream(new FakeChatWindow(Top), studio, NullLogger<ChatWindowOnStream>.Instance);

        await EventuallyAsync(() => onStream.ViewersCanSee);
    }

    [Fact]
    public async Task A_display_capture_obs_is_too_slow_to_describe_counts_as_showing_it()
    {
        ChatWindowOnStream.LookTimeout = TimeSpan.FromMilliseconds(100);
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var window = new FakeChatWindow(null);
        using var onStream = new ChatWindowOnStream(window, studio, NullLogger<ChatWindowOnStream>.Instance);

        // The capture shows the main screen, so only not hearing back in time can make it count for the top one.
        await using (new ObsHold(server))
        {
            window.Show(Top);
            await EventuallyAsync(() => onStream.ViewersCanSee);
        }
    }

    [Fact]
    public async Task A_display_capture_obs_wont_describe_counts_as_showing_it()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var onStream = new ChatWindowOnStream(new FakeChatWindow(Top), studio, NullLogger<ChatWindowOnStream>.Instance);

        // The capture shows the main screen, so only OBS refusing to say which can make it count for the top one.
        server.FailRequestType = "GetInputSettings";
        onStream.Recheck();

        await EventuallyAsync(() => onStream.ViewersCanSee);
    }

    [Fact]
    public async Task A_display_capture_obs_says_is_gone_doesnt_count()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var onStream = new ChatWindowOnStream(new FakeChatWindow(Main), studio, NullLogger<ChatWindowOnStream>.Instance);
        await EventuallyAsync(() => onStream.ViewersCanSee);

        // Removed in OBS a moment ago, before Stream Studio heard: OBS says it can't find it. Hearing about it looks again.
        server.ChangeQuietly(() =>
        {
            server.Inputs.Remove("Screen");
            foreach (var scene in server.Scenes) scene.Items.RemoveAll(i => i.SourceName == "Screen");
        });
        onStream.Recheck();

        await EventuallyAsync(() => !onStream.ViewersCanSee);
    }

    [Fact]
    public async Task Turning_a_display_capture_on_in_obs_brings_another_look()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene", enabled: false));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        using var onStream = new ChatWindowOnStream(new FakeChatWindow(Main), studio, NullLogger<ChatWindowOnStream>.Instance);
        Assert.False(onStream.ViewersCanSee);

        server.ChangeQuietly(() => server.Scenes.Single(s => s.Name == "Scene").Items.Single(i => i.SourceName == "Screen").Enabled = true);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);

        await EventuallyAsync(() => onStream.ViewersCanSee);
    }

    [Fact]
    public async Task Once_disposed_it_stops_looking_and_drops_a_look_still_waiting_for_obs()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddInput("Screen", "monitor_capture", new JsonObject { ["monitor_id"] = MainPath }, "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var window = new FakeChatWindow(null);
        var onStream = new ChatWindowOnStream(window, studio, NullLogger<ChatWindowOnStream>.Instance);
        var changes = 0;
        onStream.Changed += (_, _) => Interlocked.Increment(ref changes);

        await using (new ObsHold(server))
        {
            window.Show(Main);
            onStream.Dispose();
            onStream.Dispose();
            window.Show(Top);
            onStream.Recheck();
        }

        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref changes));
        Assert.False(onStream.ViewersCanSee);
        Assert.Equal(0, window.Listeners);
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => ChatWindowOnStream.ShowsScreen(MainPath, null!));
        Assert.Throws<ArgumentNullException>(() => ChatWindowOnStream.ScreenCaptures(null!));
        Assert.Throws<ArgumentNullException>("window", () => new ChatWindowOnStream(null!, null!, NullLogger<ChatWindowOnStream>.Instance));
        Assert.Throws<ArgumentNullException>("studio", () => new ChatWindowOnStream(new FakeChatWindow(null), null!, NullLogger<ChatWindowOnStream>.Instance));
    }

    private static async Task<ObsStudioService> StudioAsync(ObsController controller)
    {
        var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        return studio;
    }

    private static ObsStudioState State(IReadOnlyList<ObsScene> scenes, IReadOnlyList<ObsInputInfo> inputs, IReadOnlyList<string>? drafts = null) =>
        new(true, false, null, scenes, scenes.Count > 0 ? scenes[0].Name : null, null, false, inputs, null, null, true,
            new HashSet<string>(StringComparer.Ordinal), [], "Stream Studio overlay", ObsCapabilities.None)
        {
            Drafts = new HashSet<string>(drafts ?? [], StringComparer.Ordinal),
        };

    private static ObsScene Scene(string name, params ObsSceneItem[] items) => new(name, 0, items);

    private static ObsSceneItem Item(string source, ObsSourceKind kind, bool enabled = true, bool isGroup = false) =>
        new(Interlocked.Increment(ref s_nextItemId), source, null, kind, 0, enabled, false, isGroup, ObsTransform.Identity);

    private static ObsInputInfo Input(string name, ObsSourceKind kind) => new(name, "test_kind", "test_kind", kind);

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    /// <summary>The chat window, standing on a screen the test picks (closed while null).</summary>
    private sealed class FakeChatWindow : IChatWindow
    {
        private ChatWindowScreen? _screen;

        public FakeChatWindow(ChatWindowScreen? screen) => _screen = screen;

        public event EventHandler? Changed;

        public bool IsOpen => Screen is not null;

        public bool IsLocked => true;

        public ChatWindowScreen? Screen => Volatile.Read(ref _screen);

        public int Listeners => Changed?.GetInvocationList().Length ?? 0;

        /// <summary>Opens it on a screen, or moves it there, as dragging it does.</summary>
        public void Show(ChatWindowScreen where)
        {
            Volatile.Write(ref _screen, where);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Close()
        {
            Volatile.Write(ref _screen, null);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Open() => throw new NotSupportedException();

        public void Toggle() => throw new NotSupportedException();

        public void ToggleLock() => throw new NotSupportedException();

        public void SetLocked(bool locked) => throw new NotSupportedException();
    }

    /// <summary>
    /// Keeps OBS from answering anything until disposed, by holding the fake server's lock (every request it answers
    /// takes it), so a look started meanwhile is still waiting.
    /// </summary>
    private sealed class ObsHold : IAsyncDisposable
    {
        private readonly ManualResetEventSlim _holding = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly Task _held;

        public ObsHold(FakeObsServer server)
        {
            _held = Task.Run(() => server.ChangeQuietly(() =>
            {
                _holding.Set();
                _release.Wait(TimeSpan.FromSeconds(10));
            }));
            Assert.True(_holding.Wait(TimeSpan.FromSeconds(5)), "The fake OBS didn't stop answering.");
        }

        public async ValueTask DisposeAsync()
        {
            _release.Set();
            await _held;
            _holding.Dispose();
            _release.Dispose();
        }
    }
}
