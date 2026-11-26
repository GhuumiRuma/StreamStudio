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
            var id = service.Current.Selected!.Id;
            service.Update(state =>
            {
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
        Assert.Equal(normalized.Rundown[0].Id, normalized.SelectedRundownId);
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

    [Fact]
    public void Normalizes_the_theme_the_slogan_and_which_theme_each_graphic_took_on()
    {
        var state = new ShallotState
        {
            Graphics = new ShallotGraphics
            {
                Theme = "neon",
                Slogan = "  " + new string('T', 90) + "  ",
                NetworkBugStyledWith = ShallotThemes.ClassicId,
                LowerThirdStyledWith = "neon",
                TickerStyledWith = null,
            },
        };

        var normalized = ShallotService.Normalize(state).Graphics;

        Assert.Equal(ShallotThemes.GlomerulusId, normalized.Theme);
        Assert.Equal(new string('T', 80), normalized.Slogan);
        Assert.Equal(ShallotThemes.ClassicId, normalized.NetworkBugStyledWith);
        Assert.Null(normalized.LowerThirdStyledWith);
        Assert.Null(normalized.TickerStyledWith);

        state.Graphics.Theme = ShallotThemes.ClassicId;
        state.Graphics.Slogan = null!;
        normalized = ShallotService.Normalize(state).Graphics;
        Assert.Equal((ShallotThemes.ClassicId, ""), (normalized.Theme, normalized.Slogan));
    }

    [Fact]
    public void An_old_rundown_opens_as_The_Glomerulus_and_keeps_everything_she_typed()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        File.WriteAllText(paths.ShallotFile, """
            {
              "schemaVersion": 1,
              "broadcastName": "Made-up edition",
              "rundown": [ { "id": "a", "slug": "Lead", "script": "PRIVATE SCRIPT" } ],
              "graphics": {
                "networkBug": "SHALLOT",
                "tickerLabel": "HEADLINES",
                "tickerLines": [ "Sample headline — replace before taking", "Second sample update" ],
                "networkBugTextId": "bug"
              }
            }
            """);

        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);

        var graphics = service.Current.Graphics;
        Assert.Equal(("THE GLOMERULUS", "Your filter to the TRUTH", "TRUTH ALERT"), (graphics.NetworkBug, graphics.Slogan, graphics.TickerLabel));
        Assert.Equal(ShallotGraphics.DefaultTickerLines(), graphics.TickerLines);
        Assert.Equal(ShallotThemes.GlomerulusId, graphics.Theme);
        Assert.Null(graphics.NetworkBugStyledWith);
        Assert.Equal(("Made-up edition", "PRIVATE SCRIPT"), (service.Current.BroadcastName, service.Current.Rundown.Single().Script));
    }

    [Theory]
    [InlineData("SHALLOT", "THE GLOMERULUS", ShallotThemes.GlomerulusId, ShallotGraphics.DefaultSlogan)]
    [InlineData("SHALLOT 24", "SHALLOT 24", ShallotThemes.ClassicId, "")]
    [InlineData("Shallot", "Shallot", ShallotThemes.ClassicId, "")]
    [InlineData("MY NEWS", "MY NEWS", ShallotThemes.ClassicId, "")]
    public void Only_the_old_sample_name_becomes_The_Glomerulus_and_a_network_she_named_keeps_its_look(string saved, string name, string theme, string slogan)
    {
        var state = new ShallotState { Graphics = new ShallotGraphics { NetworkBug = saved } };

        var graphics = ShallotService.Normalize(state).Graphics;

        Assert.Equal((name, theme, slogan), (graphics.NetworkBug, graphics.Theme, graphics.Slogan));
        Assert.True(graphics.GlomerulusApplied);

        // It happens once: the old name typed again, or a theme picked, stays hers.
        graphics.NetworkBug = "SHALLOT";
        graphics.Theme = ShallotThemes.GlomerulusId;
        Assert.Equal(("SHALLOT", ShallotThemes.GlomerulusId), (ShallotService.Normalize(state).Graphics.NetworkBug, state.Graphics.Theme));
    }

    [Fact]
    public void The_old_sample_ticker_switches_only_with_the_sample_name_and_only_when_she_never_changed_it()
    {
        string[] oldLines = ["Sample headline — replace before taking", "Second sample update"];
        var untouched = new ShallotGraphics { NetworkBug = "SHALLOT", TickerLabel = "HEADLINES", TickerLines = [.. oldLines] };
        var ownLines = new ShallotGraphics { NetworkBug = "SHALLOT", TickerLabel = "HEADLINES", TickerLines = [oldLines[0], "Her own update"] };
        var ownLabel = new ShallotGraphics { NetworkBug = "SHALLOT", TickerLabel = "LATEST", TickerLines = [.. oldLines] };
        var ownName = new ShallotGraphics { NetworkBug = "MY NEWS", TickerLabel = "HEADLINES", TickerLines = [.. oldLines] };

        Assert.Equal(("TRUTH ALERT", Lines(ShallotGraphics.DefaultTickerLines())), Ticker(untouched));
        Assert.Equal(("HEADLINES", Lines(ownLines.TickerLines)), Ticker(ownLines));
        Assert.Equal(("LATEST", Lines(oldLines)), Ticker(ownLabel));
        Assert.Equal(("HEADLINES", Lines(oldLines)), Ticker(ownName));

        static string Lines(IEnumerable<string> lines) => string.Join(" | ", lines);

        static (string, string) Ticker(ShallotGraphics graphics)
        {
            var normalized = ShallotService.Normalize(new ShallotState { Graphics = graphics }).Graphics;
            return (normalized.TickerLabel, Lines(normalized.TickerLines));
        }
    }
}
