using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class AddSourceModelTests
{
    private static readonly ObsListItem Cam1 = new("Front camera", "cam-1", true);
    private static readonly ObsListItem Cam2 = new("Side camera", "cam-2", true);

    private sealed class Rig : IDisposable
    {
        public readonly List<ObsSourceDraft> Cancelled = [];
        public readonly TaskCompletionSource<(IReadOnlyList<ObsListItem>, ObsSourceDraft?)> Devices = new();
        public readonly StubInterface Studio = StubInterface.Of(StubInterface.Create<IObsStudio>());
        public readonly AddSourceModel Model;
        public ObsStudioState State = ObsStudioState.Disconnected("Stream Studio overlay");
        public ObsNewSource? Added;

        public Rig(bool deviceAnswerAtOnce = true)
        {
            State = State with { Connected = true, Scenes = [new ObsScene("Main", 0, [])] };
            Studio.Set("State", State);
            Studio.On("GetInputKindsAsync", _ => Task.FromResult<IReadOnlyCollection<string>>(["dshow_input", "text_gdiplus"]));
            Studio.On(
                "GetDeviceChoicesAsync",
                _ => deviceAnswerAtOnce
                    ? Task.FromResult<(IReadOnlyList<ObsListItem>, ObsSourceDraft?)>(([Cam1, Cam2], Draft()))
                    : Devices.Task);
            Studio.On("GetCameraUsersAsync", _ => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()));
            Studio.On("CancelDraftAsync", a =>
            {
                Cancelled.Add((ObsSourceDraft)a[0]!);
                return Task.CompletedTask;
            });
            Studio.On("AddSourceAsync", a =>
            {
                Added = (ObsNewSource)a[1]!;
                return Task.FromResult(7);
            });
            var studio = (IObsStudio)(object)Studio;
            var history = new UndoHistory(new FakeTimeProvider(), NullLogger<UndoHistory>.Instance, () => 1);
            Model = new AddSourceModel(
                studio,
                StubInterface.Create<IObsAudio>(),
                StubInterface.Create<IMediaLibrary>(),
                new AppPaths(Path.Combine(Path.GetTempPath(), "ss-add-a"), Path.Combine(Path.GetTempPath(), "ss-add-l")),
                new EngineChanges(studio, history, new EngineMap(() => 1)),
                StubInterface.Create<IEngineSupervisor>(),
                StubInterface.Create<IToolsManager>(),
                new TestRelay(),
                StubInterface.Create<IObsController>(),
                new TestSettings(),
                NullLogger<AddSourceModel>.Instance);
        }

        public static ObsSourceDraft Draft() => new(ObsNewSourceType.Camera, "Camera", "dshow_input", "Main", 7);

        public void Dispose() => Model.Dispose();
    }

    [Fact]
    public async Task Choosing_a_camera_names_it_loads_the_cameras_and_picks_the_first()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");

        Assert.NotNull(rig.Model.State.Choices);
        Assert.Equal(AddSourceWords.Title(null, "Main"), rig.Model.State.Title);

        await rig.Model.PickAsync(ObsNewSourceType.Camera, null);

        var state = rig.Model.State;
        Assert.Equal(ObsNewSourceType.Camera, state.Type);
        Assert.Equal("cam-1", state.Device);
        Assert.False(state.DevicesLoading);
        Assert.NotNull(state.Draft);
        Assert.Null(state.MissingReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_camera_setup_switch_controls_whether_the_new_source_is_on(bool enabled)
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        await rig.Model.PickAsync(ObsNewSourceType.Camera, null);

        Assert.False(rig.Model.State.CameraEnabled);
        rig.Model.SetCameraEnabled(enabled);

        Assert.Equal(7, await rig.Model.SubmitAsync());
        Assert.NotNull(rig.Added);
        Assert.Equal(enabled, rig.Added.Enabled);
    }

    [Fact]
    public async Task A_device_list_that_arrives_after_going_back_is_dropped_and_its_hidden_helper_removed()
    {
        using var rig = new Rig(deviceAnswerAtOnce: false);
        await rig.Model.OpenedAsync("Main");

        var picking = rig.Model.PickAsync(ObsNewSourceType.Camera, null);
        Assert.True(rig.Model.State.DevicesLoading);
        await rig.Model.BackAsync();
        var draft = Rig.Draft();
        rig.Devices.SetResult(([Cam1], draft));
        await picking;

        Assert.Null(rig.Model.State.Type);
        Assert.Null(rig.Model.State.Draft);
        Assert.Empty(rig.Model.State.Devices);
        Assert.Equal([draft], rig.Cancelled);
    }

    [Fact]
    public async Task Going_back_removes_the_hidden_helper_that_was_made_for_the_list()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        await rig.Model.PickAsync(ObsNewSourceType.Camera, null);

        await rig.Model.BackAsync();

        Assert.Null(rig.Model.State.Type);
        Assert.Single(rig.Cancelled);
    }

    [Fact]
    public async Task Add_it_waits_until_text_is_typed_and_a_web_address_is_given()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");

        await rig.Model.PickAsync(ObsNewSourceType.Text, null);
        rig.Model.SetText(rig.Model.State.Text with { Text = "" });
        Assert.Equal(AddSourceWords.TypeText, rig.Model.State.MissingReason);
        rig.Model.SetText(rig.Model.State.Text with { Text = "Hello" });
        Assert.Null(rig.Model.State.MissingReason);

        await rig.Model.BackAsync();
        await rig.Model.PickAsync(ObsNewSourceType.WebPage, null);
        Assert.Equal(AddSourceWords.TypeAddress, rig.Model.State.MissingReason);
        rig.Model.SetUrl("https://example.com/alerts");
        Assert.Null(rig.Model.State.MissingReason);
    }

    [Fact]
    public async Task A_name_already_in_use_is_only_shown_after_it_was_typed()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        await rig.Model.PickAsync(ObsNewSourceType.Text, null);

        rig.Model.SetName("   ");

        Assert.NotNull(rig.Model.State.NameIssue);
        Assert.NotNull(rig.Model.State.ShownNameIssue);
        Assert.Equal(rig.Model.State.NameIssue, rig.Model.State.MissingReason);
    }

    [Fact]
    public async Task Every_change_redraws_even_one_that_leaves_the_window_the_same_and_nothing_redraws_after_dispose()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        var seen = new List<AddSourceState>();
        rig.Model.Changed += (sender, _) =>
        {
            Assert.Same(rig.Model, sender);
            seen.Add(rig.Model.State);
        };

        rig.Model.ClearError();
        rig.Model.ClearError();

        Assert.Equal(2, seen.Count);
        Assert.Equal(seen[0], seen[1]);

        rig.Model.Dispose();
        rig.Model.ClearError();
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public async Task Changing_a_camera_setting_sends_them_all_with_the_camera_until_another_camera_is_picked()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        await rig.Model.PickAsync(ObsNewSourceType.Camera, null);

        rig.Model.SetCameraResolution("1280x720");
        rig.Model.SetCamera(CameraField.FrameRate, "fast");
        Assert.False(rig.Model.State.Camera.SettingsTouched);

        rig.Model.SetCamera(CameraField.Flip, true);
        Assert.True(rig.Model.State.Camera.SettingsTouched);
        Assert.Equal(ObsDShowSettings.Defaults(captureCard: false) with { FlipVertically = true }, rig.Model.State.Camera.Settings);
        Assert.Equal("1280x720", rig.Model.State.Camera.Resolution);

        rig.Model.SetDevice(Cam2.Value);
        Assert.False(rig.Model.State.Camera.SettingsTouched);
        Assert.Equal(ObsDShowSettings.Defaults(captureCard: false), rig.Model.State.Camera.Settings);
    }

    [Fact]
    public async Task Closing_removes_the_hidden_helper_and_stops_listening()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync("Main");
        await rig.Model.PickAsync(ObsNewSourceType.Camera, null);

        await rig.Model.ClosedAsync();
        var changes = 0;
        rig.Model.Changed += (_, _) => changes++;
        rig.Studio.Raise("StateChanged");

        Assert.Single(rig.Cancelled);
        Assert.Equal(0, changes);
    }
}
