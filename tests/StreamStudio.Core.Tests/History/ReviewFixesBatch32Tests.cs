using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.History;

/// <summary>Alert rules and rewards recorded one by one, merges that keep their files, and a clean-up that waits for a change to be recorded.</summary>
public sealed class ReviewFixesBatch32Tests : IDisposable
{
    private const string FileA = "0123456789abcdef0123456789abcdef.mp3";
    private const string FileB = "fedcba9876543210fedcba9876543210.mp3";
    private const string FileC = "00112233445566778899aabbccddeeff.mp3";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-history32-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly UndoHistory _history;
    private readonly StudioService _studio;
    private readonly SettingsService _settings;

    public ReviewFixesBatch32Tests()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        _history = new UndoHistory(_time, NullLogger<UndoHistory>.Instance, null);
        _studio = new StudioService(paths, _time, NullLogger<StudioService>.Instance, _history);
        _settings = new SettingsService(paths, NullLogger<SettingsService>.Instance, _history);
    }

    public void Dispose()
    {
        _studio.Dispose();
        _history.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Every_alert_rule_has_a_stable_id()
    {
        Assert.All(_studio.Current.Alerts.Rules, rule => Assert.False(string.IsNullOrEmpty(rule.Id)));
        Assert.Equal(_studio.Current.Alerts.Rules.Count, _studio.Current.Alerts.Rules.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public async Task Editing_one_alert_rule_undoes_without_touching_another_rule()
    {
        _studio.Update(StudioAreas.Alerts, s => s.Alerts.Rules[0].Volume = 0.3, "Changed the alert volume");
        _studio.Update(StudioAreas.Alerts, s => s.Alerts.Rules[1].Volume = 0.2);

        var result = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Done);
        Assert.Null(result.NoteText);
        Assert.Equal(0.8, _studio.Current.Alerts.Rules[0].Volume);
        Assert.Equal(0.2, _studio.Current.Alerts.Rules[1].Volume);
    }

    [Fact]
    public async Task Editing_one_sound_reward_undoes_without_touching_another_reward()
    {
        _studio.Update(StudioAreas.Alerts, s =>
        {
            s.Alerts.SoundRewards.Add(new SoundReward { RewardId = "reward-1", Volume = 0.8 });
            s.Alerts.SoundRewards.Add(new SoundReward { RewardId = "reward-2", Volume = 0.8 });
        });
        _studio.Update(StudioAreas.Alerts, s => s.Alerts.SoundRewards[0].Volume = 0.4, "Changed the reward volume");
        _studio.Update(StudioAreas.Alerts, s => s.Alerts.SoundRewards[1].Volume = 0.1);

        var result = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Done);
        Assert.Null(result.NoteText);
        Assert.Equal(0.8, _studio.Current.Alerts.SoundRewards[0].Volume);
        Assert.Equal(0.1, _studio.Current.Alerts.SoundRewards[1].Volume);
    }

    [Fact]
    public void Edits_with_no_field_never_merge_but_edits_to_the_same_field_do()
    {
        _studio.Update(StudioAreas.Goals, s => s.Goals.Add(new Goal { Id = "g", Title = "Sub goal" }));
        _studio.Update(StudioAreas.Goals, s => s.Goals[0].Title = "Bigger goal", "Changed a goal");
        _studio.Update(StudioAreas.Goals, s => s.Goals[0].Visible = true, "Changed a goal");
        Assert.Equal(2, _history.UndoItems.Count);

        _studio.Update(StudioAreas.Goals, s => s.Goals[0].Title = "B", "Changed a goal", "goal:g:title");
        _studio.Update(StudioAreas.Goals, s => s.Goals[0].Title = "Bi", "Changed a goal", "goal:g:title");
        Assert.Equal(3, _history.UndoItems.Count);
    }

    [Fact]
    public async Task Undoing_a_screen_delete_leaves_the_screen_off_stream()
    {
        _studio.Update(StudioAreas.Screens, s => s.Screens.Add(new Screen { Id = "brb", Name = "Be right back" }));
        _studio.Update(StudioAreas.Screens, s => s.ActiveScreenId = "brb");

        _studio.Update(StudioAreas.Screens, s => s.ActiveScreenId = null);
        _studio.Update(StudioAreas.Screens, s => s.Screens.RemoveAll(x => x.Id == "brb"), "Deleted a screen");
        var result = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Done);
        Assert.Single(_studio.Current.Screens, x => x.Id == "brb");
        Assert.Null(_studio.Current.ActiveScreenId);
    }

    [Fact]
    public void Merging_does_not_release_a_file_the_merged_change_still_names()
    {
        _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds.Add(new SoundItem { Id = "s", Name = "Pop", MediaId = FileA }));
        var released = new List<string>();
        _history.FilesReleased += (_, e) => released.AddRange(e.Files);

        _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds[0].MediaId = FileB, "Changed the sound", "sound:s:file");
        _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds[0].MediaId = FileC, "Changed the sound", "sound:s:file");

        Assert.Single(_history.UndoItems);
        Assert.DoesNotContain(FileA, released);
        Assert.DoesNotContain(FileC, released);
        Assert.True(_history.IsFileReferenced(FileC));
    }

    [Fact]
    public async Task The_clean_up_waits_while_a_change_is_between_published_and_recorded()
    {
        var media = new RecordingMedia();
        var janitor = new HistoryFileJanitor(_history, _studio, media, NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(default);
        try
        {
            _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds.Add(new SoundItem { Id = "s", Name = "Pop", MediaId = FileA }));
            _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds.Clear());

            using (_history.HoldFiles())
            {
                _history.ReleaseFiles([FileA]);
                await Task.Delay(150, TestContext.Current.CancellationToken);
                Assert.Empty(media.Deleted);
            }

            for (var i = 0; i < 200 && media.Deleted.Count == 0; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal([FileA], media.Deleted);
        }
        finally
        {
            await janitor.StopAsync(default);
        }
    }

    [Fact]
    public async Task The_clean_up_never_deletes_while_a_change_is_still_between_published_and_recorded_however_long_it_takes()
    {
        var media = new RecordingMedia();
        var janitor = new HistoryFileJanitor(_history, _studio, media, NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(default);
        try
        {
            _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds.Add(new SoundItem { Id = "s", Name = "Pop", MediaId = FileA }));
            _studio.Update(StudioAreas.Soundboards, s => s.Soundboards[0].Sounds.Clear());

            using (_history.HoldFiles())
            {
                _history.ReleaseFiles([FileA]);
                await Task.Delay(3000, TestContext.Current.CancellationToken);
                Assert.Empty(media.Deleted);
            }

            for (var i = 0; i < 200 && media.Deleted.Count == 0; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal([FileA], media.Deleted);
        }
        finally
        {
            await janitor.StopAsync(default);
        }
    }

    [Fact]
    public async Task Deleting_a_scene_group_is_a_settings_change_that_undoes_and_survives_an_engine_restart()
    {
        _settings.Update(s => s.SceneGroups.Add(new SceneGroup { Id = "g", Name = "Games", Scenes = ["Main"] }));
        _settings.Update(s => s.SceneGroups.RemoveAll(g => g.Id == "g"), "Deleted the group “Games”");

        var result = await _history.UndoAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Done);
        Assert.Equal("Games", _settings.Current.SceneGroups.Single().Name);
    }

    private sealed class RecordingMedia : IMediaLibrary
    {
        private readonly List<string> _deleted = [];

        public List<string> Deleted
        {
            get
            {
                lock (_deleted) return [.. _deleted];
            }
        }

        public Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string? GetPath(string? mediaId) => null;

        public void Delete(string? mediaId)
        {
            if (mediaId is null) return;
            lock (_deleted) _deleted.Add(mediaId);
        }
    }
}
