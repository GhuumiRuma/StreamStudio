using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class SourceSettingsModelTests
{
    private sealed class Rig : IDisposable
    {
        public readonly StubInterface Studio = StubInterface.Of(StubInterface.Create<IObsStudio>());
        public readonly SourceSettingsModel Model;
        public readonly List<System.Text.Json.Nodes.JsonObject> Saved = [];
        public TaskCompletionSource<JsonElement>? Pending;

        public Rig(bool holdFirstRead = false, string kind = "text_gdiplus")
        {
            var state = ObsStudioState.Disconnected("Stream Studio overlay") with
            {
                Connected = true,
                Scenes = [new ObsScene("Main", 0, [])],
                Inputs = [new ObsInputInfo("Words", kind, kind, kind == "text_gdiplus" ? ObsSourceKind.Text : ObsSourceKind.Picture)],
            };
            Studio.Set("State", state);
            Studio.On("GetInputSettingsAsync", _ =>
            {
                if (holdFirstRead && Pending is null)
                {
                    Pending = new TaskCompletionSource<JsonElement>();
                    return Pending.Task;
                }

                return Task.FromResult(JsonDocument.Parse("""{"text":"Hello"}""").RootElement.Clone());
            });
            Studio.On("SetInputSettingsAsync", a =>
            {
                Saved.Add((System.Text.Json.Nodes.JsonObject)a[1]!);
                return Task.CompletedTask;
            });
            var studio = (IObsStudio)(object)Studio;
            var history = new UndoHistory(new FakeTimeProvider(), NullLogger<UndoHistory>.Instance, () => 1);
            Model = new SourceSettingsModel(
                studio,
                StubInterface.Create<IObsProcess>(),
                StubInterface.Create<IMediaLibrary>(),
                new AppPaths(Path.Combine(Path.GetTempPath(), "ss-ss-a"), Path.Combine(Path.GetTempPath(), "ss-ss-l")),
                new EngineChanges(studio, history, new EngineMap(() => 1)),
                new TestSettings(),
                NullLogger<SourceSettingsModel>.Instance);
            Model.SetContext("Words", state.Inputs[0].SourceKind, "Main");
        }

        public void Dispose() => Model.Dispose();
    }

    [Fact]
    public async Task Opening_a_source_reads_its_settings_into_the_form()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync();

        var state = rig.Model.State;
        Assert.False(state.Loading);
        Assert.NotNull(state.Form);
        Assert.Equal("Hello", state.Form!.Text!.Text);
        Assert.False(state.HasChanges);
        Assert.False(state.CanSave);
    }

    [Fact]
    public async Task A_read_that_finishes_after_the_window_closed_and_reopened_is_dropped()
    {
        using var rig = new Rig(holdFirstRead: true);
        var first = rig.Model.OpenedAsync();
        Assert.True(rig.Model.State.Loading);

        rig.Model.Closed();
        await rig.Model.OpenedAsync();
        Assert.NotNull(rig.Model.State.Form);

        rig.Pending!.SetResult(JsonDocument.Parse("""{"text":"Old"}""").RootElement.Clone());
        await first;

        Assert.Equal("Hello", rig.Model.State.Form!.Text!.Text);
    }

    [Fact]
    public async Task A_change_can_be_saved_and_the_window_then_closes()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync();

        rig.Model.SetText(rig.Model.State.Form!.Text! with { Text = "Hi there" });
        Assert.True(rig.Model.State.CanSave);

        Assert.True(await rig.Model.SaveAsync());
        Assert.Single(rig.Saved);
        Assert.False(rig.Model.State.Saving);
    }

    [Fact]
    public async Task Nothing_is_saved_without_a_change()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync();

        Assert.False(await rig.Model.SaveAsync());
        Assert.Empty(rig.Saved);
    }

    [Fact]
    public async Task A_change_that_keeps_the_same_state_does_not_redraw_but_any_new_one_does_until_disposed()
    {
        using var rig = new Rig();
        await rig.Model.OpenedAsync();
        var raised = 0;
        rig.Model.Changed += (sender, _) =>
        {
            Assert.Same(rig.Model, sender);
            raised++;
        };

        var before = rig.Model.State;
        rig.Model.SetContext("Words", before.Kind, "Main");
        Assert.Same(before, rig.Model.State);
        Assert.Equal(0, raised);

        rig.Model.ClearError();
        rig.Model.ClearError();
        Assert.Equal(2, raised);

        rig.Model.Dispose();
        rig.Model.ClearError();
        Assert.Equal(2, raised);
    }
}
