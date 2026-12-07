using System.Reflection;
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
    public void Editions_keep_their_own_names_rundowns_and_selection()
    {
        var state = ShallotState.CreateDefault();
        var firstId = state.ActiveEditionId!;
        state.BroadcastName = "Morning edition";
        state.Rundown[0].Slug = "Morning open";
        state.SelectedRundownId = state.Rundown[0].Id;
        state = ShallotService.Normalize(state);

        var evening = ShallotEditionEdits.Add(state, "Evening edition");
        state.Rundown.Add(new ShallotRundownItem { Slug = "Evening lead" });
        state.SelectedRundownId = state.Rundown[0].Id;
        state = ShallotService.Normalize(state);

        ShallotEditionEdits.Activate(state, firstId);
        state = ShallotService.Normalize(state);
        Assert.Equal(("Morning edition", "Morning open"), (state.BroadcastName, Assert.Single(state.Rundown, item => item.Slug == "Morning open").Slug));
        Assert.Equal(firstId, state.ActiveEditionId);

        ShallotEditionEdits.Activate(state, evening.Id);
        state = ShallotService.Normalize(state);
        Assert.Equal(("Evening edition", "Evening lead"), (state.BroadcastName, Assert.Single(state.Rundown).Slug));
        Assert.Equal(evening.Id, state.ActiveEditionId);
    }

    [Fact]
    public void Script_sections_are_resolved_by_rundown_type()
    {
        var script = new ShallotScript
        {
            Sections =
            [
                new ShallotScriptSection { RundownTypeId = ShallotRundownTypes.OpenId, Text = "Opening words" },
                new ShallotScriptSection { RundownTypeId = ShallotRundownTypes.ReportId, Text = "Report words" },
            ],
        };
        var state = new ShallotState { Scripts = [script] };
        var story = new ShallotRundownItem
        {
            ScriptId = script.Id,
            RundownTypeId = ShallotRundownTypes.ReportId,
        };

        Assert.Equal("Report words", state.ScriptTextFor(story));
        story.RundownTypeId = ShallotRundownTypes.WeatherId;
        Assert.Equal($"Opening words{Environment.NewLine}{Environment.NewLine}Report words", state.ScriptTextFor(story));
    }

    [Fact]
    public void Removing_the_last_script_clears_links_and_picks_the_most_recent_remaining_file()
    {
        var older = new ShallotScript { Name = "Older", LastTouchedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z") };
        var newer = new ShallotScript { Name = "Newer", LastTouchedAt = DateTimeOffset.Parse("2026-02-01T00:00:00Z") };
        var story = new ShallotRundownItem { ScriptId = newer.Id };
        var state = new ShallotState
        {
            Scripts = [older, newer],
            SelectedScriptId = newer.Id,
            Rundown = [story],
        };

        Assert.True(ShallotScriptEdits.Remove(state, newer.Id));

        Assert.Equal(older.Id, state.SelectedScriptId);
        Assert.Null(story.ScriptId);
    }

    [Fact]
    public async Task Editions_and_script_library_survive_saving()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var editionId = "";
        var scriptId = "";
        using (var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance))
        {
            service.Update(state =>
            {
                var script = ShallotScriptEdits.Add(state, DateTimeOffset.Parse("2026-03-04T05:06:07Z"));
                script.Name = "Saved script";
                script.Sections[0].Text = "PRIVATE SAVED WORDS";
                scriptId = script.Id;

                var edition = ShallotEditionEdits.Add(state, "Late edition");
                editionId = edition.Id;
                state.Rundown.Add(new ShallotRundownItem
                {
                    Slug = "Late lead",
                    ScriptId = scriptId,
                });
            });
            await service.FlushAsync();
        }

        using var reloaded = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        Assert.Equal(editionId, reloaded.Current.ActiveEditionId);
        Assert.Equal("Late edition", reloaded.Current.BroadcastName);
        Assert.Equal("Late lead", Assert.Single(reloaded.Current.Rundown).Slug);
        Assert.Equal("PRIVATE SAVED WORDS", reloaded.Current.Scripts.Single(script => script.Id == scriptId).Sections[0].Text);
    }

    [Fact]
    public void Defaults_network_bug_to_glomerulus()
    {
        var state = ShallotState.CreateDefault();

        Assert.Equal(ShallotGraphics.DefaultNetworkBug, state.Graphics.NetworkBug);
    }

    [Theory]
    [InlineData(null, ShallotGraphics.DefaultNetworkBug)]
    [InlineData("", ShallotGraphics.DefaultNetworkBug)]
    [InlineData("   ", ShallotGraphics.DefaultNetworkBug)]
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
              "rundown": [ { "id": "a", "kind": "topStory", "slug": "Lead", "script": "PRIVATE SCRIPT" } ],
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
        Assert.Equal(ShallotRundownTypes.TopStoryId, service.Current.Rundown.Single().RundownTypeId);
        Assert.Equal(ShallotRundownTypes.TopStoryId, Assert.Single(Assert.Single(service.Current.Scripts).Sections).RundownTypeId);
    }

    [Fact]
    public void An_old_rundown_she_had_named_THE_GLOMERULUS_herself_keeps_its_classic_look_and_no_slogan()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        File.WriteAllText(paths.ShallotFile, """
            {
              "schemaVersion": 1,
              "rundown": [ { "id": "a", "slug": "Lead" } ],
              "graphics": {
                "networkBug": "THE GLOMERULUS",
                "tickerLabel": "LATEST",
                "tickerLines": [ "Made-up update" ]
              }
            }
            """);

        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);

        var graphics = service.Current.Graphics;
        Assert.Equal(("THE GLOMERULUS", ShallotThemes.ClassicId, ""), (graphics.NetworkBug, graphics.Theme, graphics.Slogan));
        Assert.Equal(("LATEST", "Made-up update"), (graphics.TickerLabel, Assert.Single(graphics.TickerLines)));
    }

    [Fact]
    public async Task A_new_show_is_still_The_Glomerulus_when_it_is_opened_again()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using (var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance))
        {
            service.Update(state => state.BroadcastName = "Made-up edition");
            await service.FlushAsync();
        }

        using var reloaded = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);

        var graphics = reloaded.Current.Graphics;
        Assert.Equal(("THE GLOMERULUS", ShallotThemes.GlomerulusId, "Your filter to the TRUTH"), (graphics.NetworkBug, graphics.Theme, graphics.Slogan));
    }

    [Theory]
    [InlineData("SHALLOT", "THE GLOMERULUS", ShallotThemes.GlomerulusId, ShallotGraphics.DefaultSlogan)]
    [InlineData("NEWS", "THE GLOMERULUS", ShallotThemes.GlomerulusId, ShallotGraphics.DefaultSlogan)]
    [InlineData("SHALLOT 24", "SHALLOT 24", ShallotThemes.ClassicId, "")]
    [InlineData("Shallot", "Shallot", ShallotThemes.ClassicId, "")]
    [InlineData("MY NEWS", "MY NEWS", ShallotThemes.ClassicId, "")]
    public void Only_the_old_sample_name_becomes_The_Glomerulus_and_a_network_she_named_keeps_its_look(string saved, string name, string theme, string slogan)
    {
        var state = new ShallotState { Graphics = new ShallotGraphics { NetworkBug = saved, GlomerulusApplied = false } };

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
            graphics.GlomerulusApplied = false;
            var normalized = ShallotService.Normalize(new ShallotState { Graphics = graphics }).Graphics;
            return (normalized.TickerLabel, Lines(normalized.TickerLines));
        }
    }

    [Fact]
    public async Task A_burst_of_changes_is_saved_once_half_a_second_after_the_last_one()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var time = new FakeTimeProvider();
        using var service = new ShallotService(paths, time, NullLogger<ShallotService>.Instance);

        service.Update(state => state.BroadcastName = "First news");
        time.Advance(TimeSpan.FromMilliseconds(400));
        service.Edit(state => state.BroadcastName = "Evening news");
        time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.False(File.Exists(paths.ShallotFile));

        time.Advance(TimeSpan.FromMilliseconds(101));
        await WaitUntilAsync(() => File.Exists(paths.ShallotFile));
        Assert.Contains("Evening news", File.ReadAllText(paths.ShallotFile));
    }

    [Fact]
    public void Each_change_is_published_before_listeners_hear_about_it()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        var seen = new List<string>();
        service.Changed += (sender, _) =>
        {
            Assert.Same(service, sender);
            seen.Add(service.Current.BroadcastName);
        };

        var updated = service.Update(state => state.BroadcastName = "One");
        service.Edit(state => state.BroadcastName = "Two");

        Assert.Equal(["One", "Two"], seen);
        Assert.Equal("One", updated.BroadcastName);
    }

    [Fact]
    public void Closing_writes_a_change_that_was_still_waiting_and_refuses_later_ones()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        service.Update(state => state.BroadcastName = "Late news");

        service.Dispose();

        Assert.Contains("Late news", File.ReadAllText(paths.ShallotFile));
        Assert.Throws<ObjectDisposedException>(() => service.Update(state => state.BroadcastName = "Too late"));
    }

    [Fact]
    public async Task A_save_that_fails_is_kept_and_written_by_the_next_flush()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        Directory.CreateDirectory(paths.ShallotFile);
        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        service.Update(state => state.BroadcastName = "Kept news");

        await service.FlushAsync();
        Directory.Delete(paths.ShallotFile);
        await service.FlushAsync();

        Assert.Contains("Kept news", File.ReadAllText(paths.ShallotFile));
    }

    [Fact]
    public void A_damaged_file_is_restored_from_its_backup_and_says_so()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        JsonFile.Save(paths.ShallotFile, new ShallotState { BroadcastName = "Saved news" });
        File.Copy(paths.ShallotFile, paths.ShallotFile + ".bak");
        File.WriteAllText(paths.ShallotFile, "{ not json");

        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);

        Assert.Equal("Saved news", service.Current.BroadcastName);
        Assert.Equal("Your News file was damaged, so Stream Studio restored the last good copy.", service.LoadWarning);
    }

    [Fact]
    public async Task Flush_waits_for_a_save_that_is_already_writing_so_quitting_cannot_beat_it()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        using var service = new ShallotService(paths, new FakeTimeProvider(), NullLogger<ShallotService>.Instance);
        var gate = (SemaphoreSlim)typeof(JsonStateStore<ShallotState>).GetField("_saveGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken);

        // Nothing is waiting, but a save may be writing: flushing waits for it.
        var flush = service.FlushAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(flush.IsCompleted);

        gate.Release();
        await flush.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
    }
}
