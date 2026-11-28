using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Shallot;

public sealed class ShallotServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-shallot-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task Private_run_down_and_script_survive_saving()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using (var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance))
        {
            var id = service.Current.Rundown[0].Id;
            service.Update(state =>
            {
                state.SelectedRundownId = id;
                var item = state.Rundown.Single(x => x.Id == id);
                item.Headline = "A tested headline";
                item.Script = "PRIVATE SCRIPT: never send this to the viewer overlay.";
                item.RecordingPath = Path.Combine(_root, "takes", "lead.mp4");
                state.Prompter.Mirrored = true;
            });
            await service.FlushAsync();
        }

        using var reloaded = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        Assert.Equal("A tested headline", reloaded.Current.Selected!.Headline);
        Assert.Contains("PRIVATE SCRIPT", File.ReadAllText(paths.ShallotFile));
        Assert.True(reloaded.Current.Prompter.Mirrored);
        Assert.False(File.Exists(paths.StudioFile));
    }

    [Fact]
    public void Normalizes_rundown_values_and_repairs_ids()
    {
        var state = new ShallotState
        {
            Rundown =
            [
                new ShallotRundownItem { Id = "same", DurationSeconds = -1, Script = new string('x', 200_010) },
                new ShallotRundownItem { Id = "same", DurationSeconds = 999_999 },
            ],
            SelectedRundownId = "missing",
            OnAirRundownId = "missing",
            Graphics = new ShallotGraphics
            {
                TickerSpeed = double.NaN,
                TickerLines = ["   ", new string('h', 300)],
            },
            Prompter = new ShallotPrompter { FontSize = 500, ScrollSpeed = -20 },
            TransitionDurationMs = 20_001,
        };

        var normalized = ShallotService.Normalize(state);

        Assert.NotEqual(normalized.Rundown[0].Id, normalized.Rundown[1].Id);
        Assert.Null(normalized.SelectedRundownId);
        Assert.Null(normalized.Selected);
        Assert.Null(normalized.OnAirRundownId);
        Assert.Equal(60, normalized.Rundown[0].DurationSeconds);
        Assert.Equal(3600, normalized.Rundown[1].DurationSeconds);
        Assert.Equal(200_000, normalized.Rundown[0].Script.Length);
        Assert.Equal(120, normalized.Graphics.TickerSpeed);
        Assert.Single(normalized.Graphics.TickerLines);
        Assert.Equal(240, normalized.Graphics.TickerLines[0].Length);
        Assert.Equal((80d, 12d), (normalized.Prompter.FontSize, normalized.Prompter.ScrollSpeed));
        Assert.Equal(20_000, normalized.TransitionDurationMs);
    }

    [Fact]
    public void Rundown_requires_an_explicit_valid_selection()
    {
        var state = ShallotService.Normalize(ShallotState.CreateDefault());
        Assert.Null(state.Selected);

        state.SelectedRundownId = state.Rundown[1].Id;
        Assert.Equal(state.Rundown[1].Id, ShallotService.Normalize(state).Selected?.Id);

        state.SelectedRundownId = null;
        Assert.Null(ShallotService.Normalize(state).Selected);
    }

    [Fact]
    public void Defaults_network_bug_to_news()
    {
        var state = ShallotState.CreateDefault();

        Assert.Equal("NEWS", state.Graphics.NetworkBug);
    }

    [Theory]
    [InlineData(null, "NEWS")]
    [InlineData("", "NEWS")]
    [InlineData("   ", "NEWS")]
    [InlineData("  SHALLOT 24  ", "SHALLOT 24")]
    public void Normalizes_network_bug_fallback_without_replacing_custom_names(string? value, string expected)
    {
        var state = ShallotState.CreateDefault();
        state.Graphics.NetworkBug = value!;

        var normalized = ShallotService.Normalize(state);

        Assert.Equal(expected, normalized.Graphics.NetworkBug);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(0)]
    [InlineData(49)]
    public void Normalizes_too_short_transition_durations(int durationMs)
    {
        var normalized = ShallotService.Normalize(new ShallotState { TransitionDurationMs = durationMs });

        Assert.Equal(50, normalized.TransitionDurationMs);
    }

    [Fact]
    public void Recording_is_reconciled_only_with_its_bound_file()
    {
        var state = ShallotState.CreateDefault();
        var previous = state.Rundown[0];
        var next = state.Rundown[1];
        previous.RecordingPath = "previous.mp4";
        previous.Refined = true;
        next.RecordingPath = "older-next-take.mp4";
        next.Refined = true;

        Assert.False(ShallotRecordingAssociation.TryBind(
            state,
            next.Id,
            new OfflineRecordingStatus(StreamRecordingPhase.Idle, "previous.mp4")));
        Assert.Null(state.RecordingRundownId);
        Assert.Null(state.RecordingFilePath);
        Assert.False(ShallotRecordingAssociation.TryReconcile(
            state,
            new OfflineRecordingStatus(StreamRecordingPhase.Idle, "previous.mp4"),
            fileExists: true));
        Assert.Equal("previous.mp4", previous.RecordingPath);
        Assert.Equal("older-next-take.mp4", next.RecordingPath);

        Assert.True(ShallotRecordingAssociation.TryBind(
            state,
            next.Id,
            new OfflineRecordingStatus(StreamRecordingPhase.Starting, "next.mp4")));
        Assert.Equal(next.Id, state.RecordingRundownId);
        Assert.Equal("next.mp4", state.RecordingFilePath);
        Assert.Equal("older-next-take.mp4", next.RecordingPath);
        Assert.True(next.Refined);

        Assert.False(ShallotRecordingAssociation.TryReconcile(
            state,
            new OfflineRecordingStatus(StreamRecordingPhase.Idle, "previous.mp4"),
            fileExists: true));
        Assert.False(ShallotRecordingAssociation.TryReconcile(
            state,
            new OfflineRecordingStatus(StreamRecordingPhase.Recording, "next.mp4"),
            fileExists: true));

        Assert.True(ShallotRecordingAssociation.TryReconcile(
            state,
            new OfflineRecordingStatus(StreamRecordingPhase.Idle, "next.mp4"),
            fileExists: true));
        Assert.Equal("next.mp4", next.RecordingPath);
        Assert.False(next.Refined);
        Assert.Null(state.RecordingRundownId);
        Assert.Null(state.RecordingFilePath);
        Assert.Equal("previous.mp4", previous.RecordingPath);
        Assert.True(previous.Refined);
    }

    [Fact]
    public void Normalizing_drops_a_recording_association_without_an_exact_path()
    {
        var state = ShallotState.CreateDefault();
        state.RecordingRundownId = state.Rundown[0].Id;

        var normalized = ShallotService.Normalize(state);

        Assert.Null(normalized.RecordingRundownId);
        Assert.Null(normalized.RecordingFilePath);
    }
}
