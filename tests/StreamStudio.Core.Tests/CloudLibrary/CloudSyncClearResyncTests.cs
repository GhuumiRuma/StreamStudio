using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

/// <summary>Clearing the library's videos and sending them again never deletes anything on this PC, and the notes this PC keeps
/// always match what the library really holds afterwards.</summary>
public sealed class CloudSyncClearResyncTests : IDisposable
{
    private const string SignIn = "Sign in to continue.";

    private readonly CloudSyncRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private string Recording(string name, int salt) => _rig.Write(_rig.Paths.StreamRecordingsDir, name, CloudSampleFiles.Mp4((byte)salt));

    private string Clip(string name, int salt) => _rig.Write(_rig.Paths.StreamClipsDir, name, CloudSampleFiles.Mp4((byte)salt));

    private string IdOf(string path) => _rig.Journal.Find(path)!.AssetId!;

    private Task<bool> SendAsync() => _rig.Service.SendAsync(CancellationToken.None);

    [Fact]
    public async Task ReelForge_videos_are_never_removed_even_when_cloud_only_deletion_is_confirmed()
    {
        var reelForge = _rig.Api.Seed(CloudAssetRole.Export, "ReelForge.mp4", readOnly: true);
        var recording = _rig.Api.Seed(CloudAssetRole.Recording, "Recording.mp4");

        await _rig.Service.ClearVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: true, CancellationToken.None);

        Assert.Equal([recording.AssetId], _rig.Api.Deleted);
        Assert.Equal(reelForge, Assert.Single(_rig.Api.Assets));
    }

    // The library's files in the order given, as a list would hold them.
    private CloudAsset[] Held(params string[] ids) => [.. ids.Select(id => _rig.Api.Assets.Single(a => a.AssetId == id))];

    [Fact]
    public async Task Only_videos_are_removed_whatever_is_passed_in()
    {
        var recording = _rig.Api.Seed(CloudAssetRole.Recording, "a.mp4");
        var clip = _rig.Api.Seed(CloudAssetRole.Clip, "b.mp4");
        var export = _rig.Api.Seed(CloudAssetRole.Export, "c.mp4");
        var sound = _rig.Api.Seed(CloudAssetRole.Sound, "d.mp3");
        var artwork = _rig.Api.Seed(CloudAssetRole.Artwork, "e.png");
        var reel = _rig.Api.Seed(CloudAssetRole.Reel, "f.mp4");

        Assert.True(await _rig.Service.ClearVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal(new[] { recording.AssetId, clip.AssetId, export.AssetId }, _rig.Api.Deleted);
        Assert.Equal(new[] { sound.AssetId, artwork.AssetId, reel.AssetId }, _rig.Api.Assets.Select(a => a.AssetId).ToArray());
        Assert.Equal("Removed 3 videos from your library.", _rig.Service.Status.Message);
    }

    [Fact]
    public async Task A_video_listed_twice_is_removed_once()
    {
        var a = _rig.Api.Seed(CloudAssetRole.Recording, "a.mp4");
        var b = _rig.Api.Seed(CloudAssetRole.Clip, "b.mp4");

        Assert.True(await _rig.Service.ClearVideosAsync([a, b, a], includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal(new[] { a.AssetId, b.AssetId }, _rig.Api.Deleted);
        Assert.Equal("Removed 2 videos from your library.", _rig.Service.Status.Message);
    }

    [Theory]
    [InlineData(0, 0, "There are no videos to remove.")]
    [InlineData(0, 1, "1 video couldn't be removed right now.")]
    [InlineData(0, 2, "2 videos couldn't be removed right now.")]
    [InlineData(1, 0, "Removed 1 video from your library.")]
    [InlineData(3, 0, "Removed 3 videos from your library.")]
    [InlineData(1, 1, "Removed 1 video from your library. 1 video couldn't be removed right now.")]
    [InlineData(2, 3, "Removed 2 videos from your library. 3 videos couldn't be removed right now.")]
    public async Task What_a_clear_did_is_said_in_plain_words(int removed, int stuck, string expected)
    {
        var sound = _rig.Api.Seed(CloudAssetRole.Sound, "sound.mp3");
        var videos = Enumerable.Range(0, removed + stuck).Select(i => _rig.Api.Seed(CloudAssetRole.Recording, $"v{i}.mp4")).ToList();
        foreach (var video in videos.Skip(removed))
            _rig.Api.DeleteFails[video.AssetId] = new CloudLibraryException(CloudProblemKind.Busy, "Busy.");

        Assert.True(await _rig.Service.ClearVideosAsync([sound, .. videos], includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal(expected, _rig.Service.Status.Message);
        Assert.Equal(videos.Take(removed).Select(v => v.AssetId).ToArray(), _rig.Api.Deleted);
        Assert.Contains(_rig.Api.Assets, a => a.AssetId == sound.AssetId);
        Assert.False(_rig.Service.Status.Busy);
    }

    [Theory]
    [InlineData(CloudProblemKind.Busy)]
    [InlineData(CloudProblemKind.NotReady)]
    [InlineData(CloudProblemKind.Invalid)]
    public async Task A_video_the_library_cannot_remove_right_now_stays_noted_here_and_the_rest_carry_on(CloudProblemKind problem)
    {
        var first = Recording("r1.mp4", 1);
        var second = Recording("r2.mp4", 2);
        await SendAsync();
        var firstId = IdOf(first);
        var secondId = IdOf(second);
        _rig.Api.DeleteFails[firstId] = new CloudLibraryException(problem, "Not now.");

        Assert.True(await _rig.Service.ClearVideosAsync(Held(firstId, secondId), includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal("Removed 1 video from your library. 1 video couldn't be removed right now.", _rig.Service.Status.Message);
        Assert.Equal(new[] { secondId }, _rig.Api.Deleted);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(first)!.State);
        Assert.Null(_rig.Journal.Find(second));
        Assert.Equal(new[] { firstId }, _rig.Service.AssetsOnThisPc().ToArray());
    }

    [Fact]
    public async Task A_video_the_library_has_already_let_go_of_counts_as_removed()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        var stale = _rig.Api.Assets;
        _rig.Api.Remove(IdOf(path));

        Assert.True(await _rig.Service.ClearVideosAsync(stale, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal("Removed 1 video from your library.", _rig.Service.Status.Message);
        Assert.Empty(_rig.Api.Deleted);
        Assert.Null(_rig.Journal.Find(path));
    }

    [Fact]
    public async Task Being_signed_out_part_way_stops_the_clear_and_only_what_was_removed_is_forgotten()
    {
        var first = Recording("r1.mp4", 1);
        var second = Recording("r2.mp4", 2);
        var third = Recording("r3.mp4", 3);
        await SendAsync();
        var ids = new[] { first, second, third }.Select(IdOf).ToArray();
        _rig.Api.DeleteFails[ids[1]] = new CloudLibraryException(CloudProblemKind.SignInRequired, SignIn);

        Assert.True(await _rig.Service.ClearVideosAsync(Held(ids), includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(SignIn, _rig.Service.Status.Message);
        Assert.False(_rig.Service.Status.Busy);
        Assert.Equal(new[] { ids[0] }, _rig.Api.Deleted);
        Assert.Null(_rig.Journal.Find(first));
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(second)!.State);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(third)!.State);
    }

    [Fact]
    public async Task Stopping_a_clear_part_way_keeps_what_was_removed_removed_and_the_next_one_carries_on()
    {
        var first = Recording("r1.mp4", 1);
        var second = Recording("r2.mp4", 2);
        var third = Recording("r3.mp4", 3);
        await SendAsync();
        var ids = new[] { first, second, third }.Select(IdOf).ToArray();
        _rig.Api.OnDelete = id =>
        {
            if (id == ids[1]) _rig.Service.Stop();
            return Task.CompletedTask;
        };

        Assert.True(await _rig.Service.ClearVideosAsync(Held(ids), includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal("Stopped.", _rig.Service.Status.Message);
        Assert.Equal(new[] { ids[0] }, _rig.Api.Deleted);
        Assert.Null(_rig.Journal.Find(first));
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(second)!.State);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(third)!.State);

        _rig.Api.OnDelete = null;
        Assert.True(await _rig.Service.ClearVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal("Removed 2 videos from your library.", _rig.Service.Status.Message);
        Assert.Empty(_rig.Api.Assets);
    }

    [Fact]
    public async Task While_clearing_the_status_names_the_video_being_removed()
    {
        var first = _rig.Api.Seed(CloudAssetRole.Recording, "first.mp4");
        var second = _rig.Api.Seed(CloudAssetRole.Clip, "second.mp4");
        var seen = new List<string>();
        _rig.Api.OnDelete = _ =>
        {
            seen.Add($"{_rig.Service.Status.Busy}: {_rig.Service.Status.Current}");
            return Task.CompletedTask;
        };

        await _rig.Service.ClearVideosAsync([first, second], includeOnlyInLibrary: true, CancellationToken.None);

        Assert.Equal(new[] { "True: first.mp4", "True: second.mp4" }, seen);
        Assert.False(_rig.Service.Status.Busy);
    }

    [Fact]
    public async Task Clearing_never_touches_the_files_on_this_PC_and_the_next_send_puts_the_videos_back()
    {
        var recording = Recording("r.mp4", 1);
        var clip = Clip("c.mp4", 2);
        await SendAsync();
        var recordingBytes = await File.ReadAllBytesAsync(recording);
        var clipBytes = await File.ReadAllBytesAsync(clip);

        Assert.True(await _rig.Service.ClearVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Empty(_rig.Api.Assets);
        Assert.Empty(_rig.Service.AssetsOnThisPc());
        Assert.Equal(recordingBytes, await File.ReadAllBytesAsync(recording));
        Assert.Equal(clipBytes, await File.ReadAllBytesAsync(clip));

        Assert.True(await SendAsync());

        Assert.Equal(2, _rig.Service.Status.Sent);
        Assert.Equal(2, _rig.Api.Assets.Count(a => a.State == CloudAssetState.Committed));
    }

    [Fact]
    public async Task A_video_whose_copy_on_this_PC_has_gone_since_the_page_looked_stays_in_the_library_unless_she_agreed_to_lose_it()
    {
        var here = Recording("r1.mp4", 1);
        var gone = Recording("r2.mp4", 2);
        await SendAsync();
        var hereId = IdOf(here);
        var goneId = IdOf(gone);
        var shown = Held(hereId, goneId);
        File.Delete(gone);

        Assert.True(await _rig.Service.ClearVideosAsync(shown, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(new[] { hereId }, _rig.Api.Deleted);
        Assert.Equal(new[] { goneId }, _rig.Api.Assets.Select(a => a.AssetId).ToArray());
        Assert.Equal("Removed 1 video from your library. 1 video was left in your library because it is no longer on this PC.", _rig.Service.Status.Message);
        Assert.Null(_rig.Journal.Find(here));
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(gone)!.State);
        Assert.False(_rig.Service.Status.Busy);
    }

    [Fact]
    public async Task A_video_whose_copy_on_this_PC_has_gone_is_removed_when_she_agreed_to_lose_it()
    {
        var gone = Recording("r.mp4", 1);
        await SendAsync();
        var goneId = IdOf(gone);
        var shown = Held(goneId);
        File.Delete(gone);

        Assert.True(await _rig.Service.ClearVideosAsync(shown, includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal(new[] { goneId }, _rig.Api.Deleted);
        Assert.Empty(_rig.Api.Assets);
        Assert.Equal("Removed 1 video from your library.", _rig.Service.Status.Message);
        Assert.Null(_rig.Journal.Find(gone));
    }

    [Fact]
    public async Task A_recording_replaced_on_this_PC_since_it_was_sent_counts_as_gone()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        var id = IdOf(path);
        var shown = Held(id);
        await File.WriteAllBytesAsync(path, [.. CloudSampleFiles.Mp4(9), 0]);

        Assert.True(await _rig.Service.ClearVideosAsync(shown, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Empty(_rig.Api.Deleted);
        Assert.Equal("1 video was left in your library because it is no longer on this PC.", _rig.Service.Status.Message);
        Assert.Equal(id, Assert.Single(_rig.Api.Assets).AssetId);
    }

    [Fact]
    public async Task A_video_still_being_sent_is_removed_without_asking_where_it_came_from()
    {
        var sending = _rig.Api.Seed(CloudAssetRole.Recording, "a.mp4", CloudAssetState.Pending);

        Assert.True(await _rig.Service.ClearVideosAsync([sending], includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(new[] { sending.AssetId }, _rig.Api.Deleted);
        Assert.Equal("Removed 1 video from your library.", _rig.Service.Status.Message);
    }

    [Theory]
    [InlineData(0, 0, 1, "1 video was left in your library because it is no longer on this PC.")]
    [InlineData(0, 0, 2, "2 videos were left in your library because they are no longer on this PC.")]
    [InlineData(1, 0, 1, "Removed 1 video from your library. 1 video was left in your library because it is no longer on this PC.")]
    [InlineData(2, 1, 3, "Removed 2 videos from your library. 1 video couldn't be removed right now. 3 videos were left in your library because they are no longer on this PC.")]
    public async Task What_was_left_because_it_is_no_longer_on_this_PC_is_said_in_plain_words(int removed, int stuck, int left, string expected)
    {
        var paths = Enumerable.Range(0, removed + stuck + left).Select(i => Recording($"r{i}.mp4", i + 1)).ToList();
        await SendAsync();
        var ids = paths.Select(IdOf).ToArray();
        foreach (var path in paths.Skip(removed + stuck)) File.Delete(path);
        foreach (var id in ids.Skip(removed).Take(stuck))
            _rig.Api.DeleteFails[id] = new CloudLibraryException(CloudProblemKind.Busy, "Busy.");

        Assert.True(await _rig.Service.ClearVideosAsync(Held(ids), includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(expected, _rig.Service.Status.Message);
        Assert.Equal(ids.Take(removed).ToArray(), _rig.Api.Deleted);
        Assert.Equal(ids.Skip(removed).Order(StringComparer.Ordinal), _rig.Api.Assets.Select(a => a.AssetId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Clear_and_resync_sends_this_PCs_videos_again_and_says_what_it_did()
    {
        var first = Recording("r1.mp4", 1);
        var second = Recording("r2.mp4", 2);
        var clip = Clip("c.mp4", 3);
        await SendAsync();
        var before = new[] { first, second, clip }.Select(IdOf).ToArray();
        _rig.Api.Seed(CloudAssetRole.Export, "somewhere-else.mp4");

        Assert.True(await _rig.Service.ClearAndResyncVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal("Removed 4 videos from your library. 3 recordings and clips were sent again.", _rig.Service.Status.Message);
        Assert.Equal(4, _rig.Api.Deleted.Count);
        var now = _rig.Api.Assets;
        Assert.Equal(3, now.Count);
        Assert.All(now, asset => Assert.Equal(CloudAssetState.Committed, asset.State));
        Assert.Empty(now.Select(a => a.AssetId).Intersect(before));
        foreach (var path in new[] { first, second, clip })
        {
            Assert.True(File.Exists(path));
            Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State);
            Assert.Contains(now, a => a.AssetId == IdOf(path));
        }
    }

    [Fact]
    public async Task Clear_and_resync_leaves_a_video_that_is_no_longer_on_this_PC_and_sends_the_rest_again()
    {
        var here = Recording("r1.mp4", 1);
        var gone = Recording("r2.mp4", 2);
        await SendAsync();
        var hereId = IdOf(here);
        var goneId = IdOf(gone);
        var shown = Held(hereId, goneId);
        File.Delete(gone);

        Assert.True(await _rig.Service.ClearAndResyncVideosAsync(shown, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(
            "Removed 1 video from your library. 1 video was left in your library because it is no longer on this PC. 1 recording or clip was sent again.",
            _rig.Service.Status.Message);
        Assert.Equal(new[] { hereId }, _rig.Api.Deleted);
        Assert.Equal(2, _rig.Api.Assets.Count);
        Assert.Contains(_rig.Api.Assets, a => a.AssetId == goneId);
        Assert.NotEqual(hereId, IdOf(here));
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(here)!.State);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(gone)!.State);
    }

    [Fact]
    public async Task Clear_and_resync_with_nothing_on_this_PC_to_send_says_so()
    {
        var recording = _rig.Api.Seed(CloudAssetRole.Recording, "a.mp4");
        var export = _rig.Api.Seed(CloudAssetRole.Export, "b.mp4");

        Assert.True(await _rig.Service.ClearAndResyncVideosAsync([recording, export], includeOnlyInLibrary: true, CancellationToken.None));

        Assert.Equal("Removed 2 videos from your library. There was nothing on this PC to send again.", _rig.Service.Status.Message);
        Assert.Empty(_rig.Api.Assets);
    }

    [Fact]
    public async Task A_sign_in_problem_while_sending_again_is_all_that_is_said_and_a_later_send_finishes_the_job()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        _rig.Api.Refuse = new CloudLibraryException(CloudProblemKind.SignInRequired, SignIn);

        Assert.True(await _rig.Service.ClearAndResyncVideosAsync(_rig.Api.Assets, includeOnlyInLibrary: false, CancellationToken.None));

        Assert.Equal(SignIn, _rig.Service.Status.Message);
        Assert.Empty(_rig.Api.Assets);
        Assert.Null(_rig.Journal.Find(path));

        _rig.Api.Refuse = null;
        Assert.True(await SendAsync());

        Assert.Equal(1, _rig.Service.Status.Sent);
        Assert.Equal(CloudAssetState.Committed, Assert.Single(_rig.Api.Assets).State);
    }

    [Fact]
    public async Task A_plain_send_trusts_its_notes_but_a_resync_sends_a_video_the_library_has_lost_again()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        var lost = IdOf(path);
        _rig.Api.Remove(lost);

        Assert.True(await SendAsync());
        Assert.Empty(_rig.Api.Assets);

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("1 recording or clip was sent.", _rig.Service.Status.Message);
        var entry = _rig.Journal.Find(path)!;
        Assert.Equal(CloudSyncState.Sent, entry.State);
        Assert.NotEqual(lost, entry.AssetId);
        Assert.Equal(entry.AssetId, Assert.Single(_rig.Api.Assets).AssetId);
    }

    [Fact]
    public async Task Resync_leaves_a_video_the_library_still_has_alone()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        var id = IdOf(path);

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("Nothing new needed sending.", _rig.Service.Status.Message);
        Assert.Equal(1, _rig.Api.Starts);
        Assert.Equal(id, IdOf(path));
    }

    [Fact]
    public async Task Resync_gives_a_turned_down_recording_another_look_but_not_a_sound()
    {
        var recording = Recording("r.mp4", 1);
        var sound = _rig.Write(_rig.Paths.MediaDir, "a.mp3", CloudSampleFiles.Mp3());
        _rig.Api.Refuse = new CloudLibraryException(CloudProblemKind.Invalid, "The library turned that one down.");
        await SendAsync();
        Assert.Equal(CloudSyncState.KeptHere, _rig.Journal.Find(recording)!.State);
        Assert.Equal(CloudSyncState.KeptHere, _rig.Journal.Find(sound)!.State);
        _rig.Api.Refuse = null;

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("1 recording or clip was sent.", _rig.Service.Status.Message);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(recording)!.State);
        Assert.Equal(CloudSyncState.KeptHere, _rig.Journal.Find(sound)!.State);
        Assert.Equal(3, _rig.Api.Starts);
    }

    [Fact]
    public async Task Resync_only_looks_at_recordings_and_clips_so_a_sound_the_library_lost_is_left_for_a_plain_send()
    {
        var sound = _rig.Write(_rig.Paths.MediaDir, "a.mp3", CloudSampleFiles.Mp3());
        Recording("r.mp4", 1);
        await SendAsync();
        var soundId = IdOf(sound);
        _rig.Api.Remove(soundId);
        var starts = _rig.Api.Starts;

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("Nothing new needed sending.", _rig.Service.Status.Message);
        Assert.Equal(starts, _rig.Api.Starts);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(sound)!.State);
        Assert.Equal(soundId, IdOf(sound));
    }

    [Fact]
    public async Task Resync_sends_again_a_video_noted_as_sent_with_no_record_of_which_library_file_it_became()
    {
        var path = Recording("r.mp4", 1);
        var info = new FileInfo(path);
        _rig.Journal.Set(new CloudSyncEntry
        {
            Path = path,
            Bytes = info.Length,
            ModifiedTicks = info.LastWriteTimeUtc.Ticks,
            State = CloudSyncState.Sent,
        });

        Assert.True(await SendAsync());
        Assert.Equal(0, _rig.Api.Starts);

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("1 recording or clip was sent.", _rig.Service.Status.Message);
        Assert.Equal(1, _rig.Api.Starts);
        Assert.NotNull(_rig.Journal.Find(path)!.AssetId);
    }

    [Fact]
    public async Task Resync_that_cannot_reach_the_library_says_why_and_changes_nothing()
    {
        var path = Recording("r.mp4", 1);
        await SendAsync();
        var id = IdOf(path);
        var starts = _rig.Api.Starts;
        _rig.Api.ListFails = new CloudLibraryException(CloudProblemKind.Unavailable, "The library can't be reached right now.");

        Assert.True(await _rig.Service.ResyncVideosAsync(CancellationToken.None));

        Assert.Equal("The library can't be reached right now.", _rig.Service.Status.Message);
        Assert.False(_rig.Service.Status.Busy);
        Assert.Equal(starts, _rig.Api.Starts);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State);
        Assert.Equal(id, IdOf(path));
    }
}
