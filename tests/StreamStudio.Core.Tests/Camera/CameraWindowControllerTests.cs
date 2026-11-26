#pragma warning disable CS0067
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Camera;

/// <summary>
/// The camera window, apart from drawing it: it opens only when she pops it out, closes, opens again next time when it
/// was open as Stream Studio quit, and tells the engine which camera to draw, or the whole picture. The window, the
/// engine and her sources are fakes. She has two cameras: "Cam" and "Capture card".
/// </summary>
public sealed class CameraWindowControllerTests
{
    private readonly FakeHost _host = new();
    private readonly InMemorySettings _settings = new();
    private readonly IObsStudio _studio = DispatchProxy.Create<IObsStudio, StudioProxy>();
    private readonly FakeConnection _obs = new();
    private readonly FakeFeed _feed = new();

    public CameraWindowControllerTests() => Studio.State = State("Cam", "Capture card");

    private StudioProxy Studio => (StudioProxy)_studio;

    [Fact]
    public void It_starts_closed_with_her_first_camera_ready()
    {
        using var window = NewWindow();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(["Cam", "Capture card"], window.Cameras);
        Assert.Equal(FrameFeedChoice.Source("Cam"), window.Showing);
        Assert.Equal([FrameFeedChoice.Source("Cam")], _feed.Choices);
        Assert.True(_host.HasListeners);
        Assert.True(Studio.HasListeners);
        Assert.True(_obs.HasListeners);
        Assert.True(_feed.HasListeners);
    }

    [Fact]
    public void Popping_it_out_shows_it_and_remembers_it_once()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Open();
        window.Open();

        Assert.True(window.IsOpen);
        Assert.Equal([true], _host.Applied);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
        Assert.Equal([FrameFeedChoice.Source("Cam")], _feed.Choices);
    }

    [Fact]
    public void Closing_it_hides_it_and_it_stays_closed_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Close();
        window.Close();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.False(_settings.Current.CameraWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Closing_it_when_it_isnt_open_does_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Close();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void The_pop_out_button_and_the_tray_toggle_it()
    {
        using var window = NewWindow();

        window.Toggle();
        Assert.True(window.IsOpen);
        Assert.True(_settings.Current.CameraWindow.Open);

        window.Toggle();
        Assert.False(window.IsOpen);
        Assert.False(_settings.Current.CameraWindow.Open);

        Assert.Equal([true, false], _host.Applied);
        Assert.Equal(2, _settings.Updates);
    }

    [Fact]
    public void It_opens_again_at_start_when_it_was_open_as_Stream_Studio_quit()
    {
        _settings.Update(s =>
        {
            s.VideoEngine = VideoEngineKind.BuiltIn;
            s.CameraWindow.Open = true;
        });
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.RestoreAtStart();

        Assert.True(window.IsOpen);
        Assert.Equal([true], _host.Applied);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void It_stays_closed_at_start_when_she_closed_it()
    {
        _settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
        using var window = NewWindow();

        window.RestoreAtStart();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(1, _settings.Updates);
    }

    [Theory]
    [InlineData(VideoEngineKind.OwnObs)]
    [InlineData(null)]
    public void It_stays_closed_at_start_without_the_built_in_engine(VideoEngineKind? engine)
    {
        // Her own OBS can't draw it. It's still remembered as open, for when she switches back.
        _settings.Update(s =>
        {
            s.VideoEngine = engine;
            s.CameraWindow.Open = true;
        });
        using var window = NewWindow();

        window.RestoreAtStart();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void Quitting_closes_it_but_it_opens_again_next_time()
    {
        _settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);

        // Nothing opens it again, moves it, or changes what's remembered, while Stream Studio is closing.
        window.Open();
        window.Toggle();
        window.RestoreAtStart();
        window.ResizePicture(640);
        window.BringToFront();
        _host.PressClose();
        _host.WindowsClosedIt();
        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.Empty(_host.Resized);
        Assert.Equal(0, _host.BroughtToFront);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Quitting_while_it_is_closed_keeps_it_closed_next_time()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.False(_settings.Current.CameraWindow.Open);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Its_close_button_closes_it_and_it_stays_closed_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.PressClose();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.False(_settings.Current.CameraWindow.Open);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void When_Windows_closes_it_it_still_opens_again_next_time()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.WindowsClosedIt();

        Assert.False(window.IsOpen);
        Assert.Equal([true, false], _host.Applied);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);

        // She can pop it out again straight away. It's still remembered as open, so there's nothing to save.
        window.Open();

        Assert.True(window.IsOpen);
        Assert.Equal([true, false, true], _host.Applied);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void The_window_closing_when_it_isnt_open_does_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.WindowsClosedIt();
        _host.PressClose();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void It_still_opens_and_closes_when_nothing_can_be_remembered()
    {
        using var window = NewWindow();
        _settings.Fail = true;

        window.Open();
        Assert.True(window.IsOpen);

        window.ShowCamera("Capture card");
        window.ShowWholePicture();
        _obs.Rename("Cam", "Face cam");

        window.Close();
        Assert.False(window.IsOpen);

        Assert.Equal([true, false], _host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(FrameFeedChoice.Source("Cam"), window.Showing);
    }

    [Fact]
    public async Task Opening_and_closing_from_many_threads_ends_with_the_window_and_what_is_remembered_agreeing()
    {
        using var window = NewWindow();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
        {
            for (var n = 0; n < 200; n++)
            {
                switch ((thread + n) % 3)
                {
                    case 0: window.Open(); break;
                    case 1: window.Close(); break;
                    default: window.Toggle(); break;
                }
            }
        })));

        // The window is only told about real changes, in order, and ends up the way the controller says.
        Assert.True(_host.Applied[0]);
        for (var i = 1; i < _host.Applied.Count; i++)
        {
            Assert.NotEqual(_host.Applied[i - 1], _host.Applied[i]);
        }

        Assert.Equal(window.IsOpen, _host.Applied[^1]);
        Assert.Equal(window.IsOpen, _settings.Current.CameraWindow.Open);
    }

    [Fact]
    public async Task Opening_closing_and_picking_from_many_threads_never_gets_stuck_and_ends_agreeing()
    {
        using var window = NewWindow();

        // Each takes the window's locks its own way: saving her pick, her cameras changing, the window opening and closing.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
        {
            for (var n = 0; n < 100; n++)
            {
                switch ((thread + n) % 6)
                {
                    case 0: window.Toggle(); break;
                    case 1: window.ShowCamera(n % 4 == 1 ? "Cam" : "Capture card"); break;
                    case 2: window.ShowWholePicture(); break;
                    case 3: Studio.Raise(); break;
                    case 4: _settings.Update(s => s.CameraWindow.WholePicture = false); break;
                    default: window.Close(); break;
                }
            }
        }))).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        var saved = _settings.Current.CameraWindow;
        Assert.Equal(window.IsOpen, saved.Open);
        Assert.Equal(window.IsOpen, _host.Applied[^1]);
        Assert.Equal(CameraWindowChoice.Pick(saved.Camera, saved.WholePicture, window.Cameras), window.Showing);
        Assert.Equal(window.Showing, _feed.Choices[^1]);
    }

    [Fact]
    public void Picking_a_camera_shows_it_and_remembers_it_once()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.ShowCamera("Capture card");
        window.ShowCamera("Capture card");

        Assert.Equal(FrameFeedChoice.Source("Capture card"), window.Showing);
        Assert.Equal([FrameFeedChoice.Source("Cam"), FrameFeedChoice.Source("Capture card")], _feed.Choices);
        Assert.Equal("Capture card", _settings.Current.CameraWindow.Camera);
        Assert.False(_settings.Current.CameraWindow.WholePicture);
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
        Assert.False(window.IsOpen);
    }

    [Fact]
    public void Showing_everything_viewers_see_keeps_her_camera_for_when_she_goes_back()
    {
        using var window = NewWindow();
        window.ShowCamera("Capture card");

        window.ShowWholePicture();
        window.ShowWholePicture();

        Assert.Equal(FrameFeedChoice.Picture, window.Showing);
        Assert.True(_settings.Current.CameraWindow.WholePicture);
        Assert.Equal("Capture card", _settings.Current.CameraWindow.Camera);
        Assert.Equal(2, _settings.Updates);

        window.ShowCamera("Capture card");

        Assert.Equal(FrameFeedChoice.Source("Capture card"), window.Showing);
        Assert.False(_settings.Current.CameraWindow.WholePicture);
        Assert.Equal(3, _settings.Updates);
        Assert.Equal(
            [FrameFeedChoice.Source("Cam"), FrameFeedChoice.Source("Capture card"), FrameFeedChoice.Picture, FrameFeedChoice.Source("Capture card")],
            _feed.Choices);
    }

    [Fact]
    public void A_camera_needs_a_name()
    {
        using var window = NewWindow();

        Assert.Throws<ArgumentNullException>(() => window.ShowCamera(null!));
        Assert.Throws<ArgumentException>(() => window.ShowCamera(""));
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(FrameFeedChoice.Source("Cam"), window.Showing);
    }

    [Fact]
    public void Renaming_her_camera_keeps_it_showing()
    {
        using var window = NewWindow();
        window.ShowCamera("Capture card");

        _obs.Rename("Capture card", "Elgato");
        Studio.State = State("Cam", "Elgato");
        Studio.Raise();

        Assert.Equal("Elgato", _settings.Current.CameraWindow.Camera);
        Assert.Equal(FrameFeedChoice.Source("Elgato"), window.Showing);
        Assert.Equal(["Cam", "Elgato"], window.Cameras);
        Assert.Equal(FrameFeedChoice.Source("Elgato"), _feed.Choices[^1]);
        Assert.Equal(2, _settings.Updates);
    }

    [Fact]
    public void Renaming_another_source_changes_nothing()
    {
        using var window = NewWindow();
        window.ShowCamera("Capture card");

        _obs.Rename("Cam", "Face cam");

        Assert.Equal("Capture card", _settings.Current.CameraWindow.Camera);
        Assert.Equal(FrameFeedChoice.Source("Capture card"), window.Showing);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void Renames_it_cant_read_and_other_news_are_ignored()
    {
        using var window = NewWindow();
        window.ShowCamera("Capture card");

        _obs.Emit("InputNameChanged", new { oldInputName = "Capture card" });
        _obs.Emit("InputNameChanged", new { inputName = "Elgato" });
        _obs.Emit("InputNameChanged", new { oldInputName = "", inputName = "Elgato" });
        _obs.Emit("InputNameChanged", new { oldInputName = "Capture card", inputName = "" });
        _obs.Emit("InputNameChanged", new { oldInputName = "Capture card", inputName = "Capture card" });
        _obs.Emit("InputNameChanged", 42);
        _obs.Emit("InputCreated", new { oldInputName = "Capture card", inputName = "Elgato" });

        Assert.Equal("Capture card", _settings.Current.CameraWindow.Camera);
        Assert.Equal(FrameFeedChoice.Source("Capture card"), window.Showing);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void Before_the_engine_is_ready_it_shows_nothing_until_her_cameras_arrive()
    {
        Studio.State = ObsStudioState.Disconnected("Stream Studio overlay");
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        Assert.Equal(FrameFeedChoice.Nothing, window.Showing);
        Assert.Empty(window.Cameras);
        Assert.Empty(_feed.Choices);

        Studio.State = State("Cam", "Capture card");
        Studio.Raise();

        Assert.Equal(FrameFeedChoice.Source("Cam"), window.Showing);
        Assert.Equal([FrameFeedChoice.Source("Cam")], _feed.Choices);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_new_camera_is_passed_on_so_a_missing_one_is_looked_for_again()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        Studio.State = State("Cam", "Capture card", "Elgato");
        Studio.Raise();

        Assert.Equal(["Cam", "Capture card", "Elgato"], window.Cameras);
        Assert.Equal([FrameFeedChoice.Source("Cam"), FrameFeedChoice.Source("Cam")], _feed.Choices);
        Assert.Equal(1, changes);

        // Nothing she can see changed.
        Studio.Raise();

        Assert.Equal(2, _feed.Choices.Length);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void When_she_swaps_her_only_camera_it_shows_the_new_one_and_goes_back_when_the_old_one_returns()
    {
        using var window = NewWindow();
        window.ShowCamera("Capture card");

        Studio.State = State("Elgato");
        Studio.Raise();

        Assert.Equal(FrameFeedChoice.Source("Elgato"), window.Showing);
        Assert.Equal("Capture card", _settings.Current.CameraWindow.Camera);

        Studio.State = State("Elgato", "Capture card");
        Studio.Raise();

        Assert.Equal(FrameFeedChoice.Source("Capture card"), window.Showing);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void The_wizards_hidden_helper_cameras_arent_offered()
    {
        Studio.State = State("Cam", "Video Capture Device") with { Drafts = new HashSet<string>(StringComparer.Ordinal) { "Video Capture Device" } };
        using var window = NewWindow();

        Assert.Equal(["Cam"], window.Cameras);
    }

    [Fact]
    public void Resizing_and_bringing_it_to_the_front_only_happen_while_it_is_open()
    {
        using var window = NewWindow();

        window.ResizePicture(640);
        window.BringToFront();
        Assert.Empty(_host.Resized);
        Assert.Equal(0, _host.BroughtToFront);

        window.Open();
        window.ResizePicture(640);
        window.ResizePicture(1);
        window.ResizePicture(0);
        window.ResizePicture(int.MinValue);
        window.ResizePicture(1920);
        window.BringToFront();

        Assert.Equal([640, 1920], _host.Resized);
        Assert.Equal(1, _host.BroughtToFront);

        window.Close();
        window.ResizePicture(1280);
        window.BringToFront();

        Assert.Equal([640, 1920], _host.Resized);
        Assert.Equal(1, _host.BroughtToFront);
    }

    [Fact]
    public void Whether_its_picture_is_coming_is_the_engines_and_changes_are_passed_on()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _feed.Status = FrameFeedStatus.Running;
        _feed.Raise();

        Assert.Equal(FrameFeedStatus.Running, window.Status);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Once_disposed_it_stops_listening_and_changes_nothing()
    {
        var window = NewWindow();
        window.Open();

        window.Dispose();

        Assert.False(_host.HasListeners);
        Assert.False(Studio.HasListeners);
        Assert.False(_obs.HasListeners);
        Assert.False(_feed.HasListeners);
        window.Close();
        window.Toggle();
        window.ResizePicture(640);
        window.BringToFront();
        window.CloseForQuit();
        _settings.Update(s => s.CameraWindow.Camera = "Capture card");
        Assert.Equal([true], _host.Applied);
        Assert.Empty(_host.Resized);
        Assert.Equal(0, _host.BroughtToFront);
        Assert.True(_settings.Current.CameraWindow.Open);
        Assert.Equal([FrameFeedChoice.Source("Cam")], _feed.Choices);
    }

    [Fact]
    public void It_needs_its_parts()
    {
        var logger = NullLogger<CameraWindowController>.Instance;

        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(null!, _studio, _obs, _feed, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(_settings, null!, _obs, _feed, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(_settings, _studio, null!, _feed, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(_settings, _studio, _obs, null!, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(_settings, _studio, _obs, _feed, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new CameraWindowController(_settings, _studio, _obs, _feed, _host, null!));
        Assert.Throws<ArgumentNullException>(() => CameraWindowChoice.Cameras(null!));
        Assert.Throws<ArgumentNullException>(() => CameraWindowChoice.Pick("Cam", false, null!));
    }

    [Theory]
    [InlineData(null, false, "Cam|Elgato", "Cam", false)]
    [InlineData("", false, "Cam|Elgato", "Cam", false)]
    [InlineData(null, false, "", null, false)]
    [InlineData("Elgato", false, "Cam|Elgato", "Elgato", false)]
    [InlineData("Elgato", true, "Cam|Elgato", null, true)]
    [InlineData(null, true, "", null, true)]
    [InlineData("Old cam", false, "Elgato", "Elgato", false)]
    [InlineData("elgato", false, "Elgato", "Elgato", false)]
    [InlineData("Old cam", false, "Cam|Elgato", "Old cam", false)]
    [InlineData("Old cam", false, "", "Old cam", false)]
    public void It_shows_what_she_picked_or_her_first_camera_or_the_only_one_she_has_now(
        string? camera, bool wholePicture, string cameras, string? expectedSource, bool expectedWholePicture)
    {
        var choice = CameraWindowChoice.Pick(camera, wholePicture, cameras.Split('|', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(new FrameFeedChoice(expectedSource, expectedWholePicture), choice);
    }

    [Fact]
    public void Her_cameras_are_her_camera_and_capture_card_sources_in_order()
    {
        var state = ObsStudioState.Disconnected("Stream Studio overlay") with
        {
            Connected = true,
            Inputs =
            [
                new ObsInputInfo("Mic", "wasapi_input_capture", "wasapi_input_capture", ObsSourceKind.Microphone),
                new ObsInputInfo("Webcam", "dshow_input", "dshow_input", ObsSourceKind.Camera),
                new ObsInputInfo("Game", "game_capture", "game_capture", ObsSourceKind.Game),
                new ObsInputInfo("Elgato", "dshow_input", "dshow_input", ObsSourceKind.Camera),
                new ObsInputInfo("Screen", "monitor_capture", "monitor_capture", ObsSourceKind.Screen),
            ],
        };

        Assert.Equal(["Webcam", "Elgato"], CameraWindowChoice.Cameras(state));
    }

    private CameraWindowController NewWindow() => new(_settings, _studio, _obs, _feed, _host, NullLogger<CameraWindowController>.Instance);

    private static ObsStudioState State(params string[] cameras) =>
        ObsStudioState.Disconnected("Stream Studio overlay") with
        {
            Connected = true,
            Inputs = cameras.Select(c => new ObsInputInfo(c, "dshow_input", "dshow_input", ObsSourceKind.Camera)).ToArray(),
        };

    /// <summary>Her sources. Only what the camera window reads is there; everything else throws.</summary>
    public class StudioProxy : DispatchProxy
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

    internal sealed class FakeConnection : IObsConnection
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
        public void Rename(string oldInputName, string inputName) => Emit("InputNameChanged", new { oldInputName, inputName });
    }

    internal sealed class FakeFeed : IEngineFrameFeed
    {
        private readonly List<FrameFeedChoice> _choices = [];

        public FrameFeedStatus Status { get; set; }

        public FrameFeedChoice[] Choices { get { lock (_choices) return [.. _choices]; } }

        public bool HasListeners => Changed is not null;

        public event EventHandler? Changed;

        public void SetBuffer(FrameFeedBufferInfo? buffer) { }

        public void SetChoice(FrameFeedChoice choice) { lock (_choices) _choices.Add(choice); }

        public void SetMaxSize(int width, int height) { }

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeHost : ICameraWindowHost
    {
        public List<bool> Applied { get; } = [];

        public List<int> Resized { get; } = [];

        public int BroughtToFront { get; private set; }

        public bool HasListeners => CloseRequested is not null || ClosedUnexpectedly is not null;

        public event EventHandler? CloseRequested;

        public event EventHandler? ClosedUnexpectedly;

        public void Apply(bool open) => Applied.Add(open);

        public void ResizePicture(int width) => Resized.Add(width);

        public void BringToFront() => BroughtToFront++;

        public void PressClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

        public void WindowsClosedIt() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
    }
}
