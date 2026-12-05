using System.Security.Cryptography;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

/// <summary>Sending a file that isn't in a format the library keeps: it is converted on this PC first and the converted copy is what is
/// sent. The original is never changed, and the copy never outlives the send.</summary>
public sealed class CloudSyncConversionTests : IDisposable
{
    private const string OneNeedsTools = "1 file needs the streaming tools before it can be sent.";

    private readonly CloudSyncRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private string Sound(string name = "a.wav", int salt = 0) => _rig.Write(_rig.Paths.MediaDir, name, CloudSampleFiles.Wav((byte)salt));

    private Task SendAsync() => _rig.Service.SendAsync(CancellationToken.None);

    private string[] Leftovers() =>
        Directory.Exists(_rig.Paths.CloudConvertDir) ? Directory.GetFiles(_rig.Paths.CloudConvertDir) : [];

    [Fact]
    public async Task A_sound_in_another_format_is_converted_and_only_the_converted_copy_is_sent()
    {
        var original = CloudSampleFiles.Wav();
        var path = _rig.Write(_rig.Paths.MediaDir, "a.wav", original);

        await SendAsync();

        var copy = _rig.Converter.LastOutputBytes!;
        var request = Assert.Single(_rig.Api.Requests);
        Assert.Equal(("a.mp3", CloudAssetKind.Audio, CloudAssetRole.Sound, "audio/mpeg"), (request.Name, request.Kind, request.Role, request.MimeType));
        Assert.Equal((long)copy.Length, request.Bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(copy)), request.Sha256);
        Assert.Null(CloudLibraryRules.Check(request));
        var stored = Assert.Single(_rig.Transport.Commits);
        Assert.Equal(copy, stored.Content);
        Assert.Equal("audio/mpeg", stored.MimeType);

        // The notes are about the file on this PC, so it isn't sent again, and nothing of the copy stays behind.
        var entry = _rig.Journal.Find(path)!;
        Assert.Equal((CloudSyncState.Sent, (long)original.Length, stored.AssetId), (entry.State, entry.Bytes, entry.AssetId));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Leftovers());
        Assert.Null(_rig.Service.Status.Message);

        await SendAsync();
        Assert.Single(_rig.Converter.Converted);
        Assert.Equal(1, _rig.Api.Starts);
    }

    [Theory]
    [InlineData("wav", "a.wav", "a.mp3", CloudAssetKind.Audio, CloudAssetRole.Sound, "audio/mpeg", CloudConversion.SoundToMp3)]
    [InlineData("ogg", "a.ogg", "a.mp3", CloudAssetKind.Audio, CloudAssetRole.Sound, "audio/mpeg", CloudConversion.SoundToMp3)]
    [InlineData("webp", "pic.webp", "pic.png", CloudAssetKind.Image, CloudAssetRole.Artwork, "image/png", CloudConversion.WebpToPng)]
    [InlineData("webp-animated", "anim.webp", "anim.gif", CloudAssetKind.Image, CloudAssetRole.Artwork, "image/gif", CloudConversion.WebpToGif)]
    public async Task Each_kind_is_sent_in_the_format_the_library_keeps(
        string sample, string name, string sentAs, CloudAssetKind kind, CloudAssetRole role, string mime, CloudConversion conversion)
    {
        var path = _rig.Write(_rig.Paths.MediaDir, name, CloudSampleFiles.Named(sample));

        await SendAsync();

        Assert.Equal((Path.GetFullPath(path), conversion), Assert.Single(_rig.Converter.Converted));
        var request = Assert.Single(_rig.Api.Requests);
        Assert.Equal((sentAs, kind, role, mime), (request.Name, request.Kind, request.Role, request.MimeType));
        Assert.Null(CloudLibraryRules.Check(request));
        Assert.Equal(mime, Assert.Single(_rig.Transport.Commits).MimeType);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State);
        Assert.True(File.Exists(path));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_WebM_sticker_stays_on_this_PC_with_the_reason_and_the_other_files_are_still_sent()
    {
        var original = CloudSampleFiles.Webm();
        var sticker = _rig.Write(_rig.Paths.MediaDir, "sticker.webm", original);
        var picture = _rig.Write(_rig.Paths.MediaDir, "pic.png", CloudSampleFiles.Png());

        await SendAsync();
        await SendAsync();

        var entry = _rig.Journal.Find(sticker)!;
        Assert.Equal((CloudSyncState.KeptHere, "The library doesn't keep WebM stickers, so this one stays on this PC."), (entry.State, entry.Reason));
        Assert.Equal("pic.png", Assert.Single(_rig.Api.Requests).Name);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(picture)!.State);
        Assert.Empty(_rig.Converter.Converted);
        Assert.Equal(original, File.ReadAllBytes(sticker));
        Assert.Empty(Leftovers());
        Assert.Null(_rig.Service.Status.Message);
    }

    [Theory]
    [InlineData(1, "1 file needs the streaming tools before it can be sent.")]
    [InlineData(2, "2 files need the streaming tools before they can be sent.")]
    [InlineData(3, "3 files need the streaming tools before they can be sent.")]
    public async Task Without_the_tools_files_that_need_converting_wait_and_are_not_remembered(int count, string message)
    {
        var paths = Enumerable.Range(0, count).Select(i => Sound($"f{i}.wav", i)).ToList();
        _rig.Converter.IsAvailable = false;

        await SendAsync();

        Assert.Equal(message, _rig.Service.Status.Message);
        Assert.Equal(0, _rig.Service.Status.Sent);
        Assert.Equal(0, _rig.Api.Starts);
        Assert.Empty(_rig.Converter.Converted);
        Assert.All(paths, path => Assert.Null(_rig.Journal.Find(path)));

        _rig.Converter.IsAvailable = true;
        await SendAsync();

        Assert.Equal(count, _rig.Service.Status.Sent);
        Assert.Null(_rig.Service.Status.Message);
        Assert.Equal(count, _rig.Converter.Converted.Count);
        Assert.All(paths, path => Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State));
    }

    [Fact]
    public async Task Without_the_tools_the_files_that_need_no_converting_are_still_sent()
    {
        var ready = _rig.Write(_rig.Paths.MediaDir, "a.mp3", CloudSampleFiles.Mp3());
        var waiting = _rig.Write(_rig.Paths.MediaDir, "b.wav", CloudSampleFiles.Wav());
        _rig.Converter.IsAvailable = false;

        await SendAsync();

        Assert.Equal(1, _rig.Service.Status.Sent);
        Assert.Equal(OneNeedsTools, _rig.Service.Status.Message);
        Assert.Equal("a.mp3", Assert.Single(_rig.Api.Requests).Name);
        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(ready)!.State);
        Assert.Null(_rig.Journal.Find(waiting));
    }

    [Fact]
    public async Task A_file_that_cannot_be_converted_stays_here_with_the_reason_until_a_retry()
    {
        const string reason = "That file couldn't be converted into a format the library keeps.";
        var path = Sound();
        _rig.Converter.Fail = new CloudLibraryException(CloudProblemKind.Invalid, reason);

        await SendAsync();
        await SendAsync();

        var entry = _rig.Journal.Find(path)!;
        Assert.Equal((CloudSyncState.KeptHere, reason), (entry.State, entry.Reason));
        Assert.Single(_rig.Converter.Converted);
        Assert.Equal(0, _rig.Api.Starts);
        Assert.True(File.Exists(path));

        _rig.Converter.Fail = null;
        _rig.Service.Retry(path);
        await SendAsync();

        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State);
        Assert.Equal("a.mp3", Assert.Single(_rig.Api.Requests).Name);
    }

    [Fact]
    public async Task Tools_that_are_not_ready_leave_the_file_waiting_and_not_remembered()
    {
        var path = Sound();
        _rig.Converter.Fail = new CloudLibraryException(CloudProblemKind.NotReady, "The streaming tools didn't start, so this file can't be sent right now.");

        await SendAsync();

        Assert.Equal(OneNeedsTools, _rig.Service.Status.Message);
        Assert.Null(_rig.Journal.Find(path));
        Assert.Equal(0, _rig.Api.Starts);

        _rig.Converter.Fail = null;
        await SendAsync();

        Assert.Equal(CloudSyncState.Sent, _rig.Journal.Find(path)!.State);
    }

    [Theory]
    [InlineData("webm")]
    [InlineData("wav")]
    [InlineData("webp")]
    public async Task A_recording_or_clip_is_never_converted(string sample)
    {
        var recording = _rig.Write(_rig.Paths.StreamRecordingsDir, "stream.mp4", CloudSampleFiles.Named(sample, 1));
        var clip = _rig.Write(_rig.Paths.StreamClipsDir, "moment.mp4", CloudSampleFiles.Named(sample, 2));

        await SendAsync();

        foreach (var path in new[] { recording, clip })
        {
            var entry = _rig.Journal.Find(path)!;
            Assert.Equal((CloudSyncState.KeptHere, "That kind of file isn't supported."), (entry.State, entry.Reason));
        }

        Assert.Empty(_rig.Converter.Converted);
        Assert.Equal(0, _rig.Api.Starts);
    }

    [Theory]
    [InlineData(CloudProblemKind.Invalid, true)]
    [InlineData(CloudProblemKind.OverLimit, true)]
    [InlineData(CloudProblemKind.Busy, false)]
    [InlineData(CloudProblemKind.NotReady, false)]
    [InlineData(CloudProblemKind.Unavailable, false)]
    [InlineData(CloudProblemKind.SignInRequired, false)]
    public async Task The_converted_copy_is_removed_however_the_send_ends(CloudProblemKind problem, bool keptHere)
    {
        var path = Sound();
        _rig.Api.Refuse = new CloudLibraryException(problem, "No.");

        await SendAsync();

        Assert.Equal(1, _rig.Api.Starts);
        Assert.Equal(keptHere, _rig.Journal.Find(path) is { State: CloudSyncState.KeptHere });
        Assert.Empty(Leftovers());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Copies_an_earlier_send_left_behind_are_swept_before_every_send_and_resync_but_not_before_a_clear()
    {
        await SendAsync();
        Assert.Equal(1, _rig.Converter.Sweeps);

        await _rig.Service.ResyncVideosAsync(CancellationToken.None);
        Assert.Equal(2, _rig.Converter.Sweeps);

        await _rig.Service.ClearAndResyncVideosAsync([], includeOnlyInLibrary: false, CancellationToken.None);
        Assert.Equal(3, _rig.Converter.Sweeps);

        await _rig.Service.ClearVideosAsync([], includeOnlyInLibrary: false, CancellationToken.None);
        Assert.Equal(3, _rig.Converter.Sweeps);
    }

    [Fact]
    public async Task The_status_says_a_file_is_being_prepared_while_it_is_converted_and_then_that_it_is_being_sent()
    {
        Sound();
        CloudSyncStatus? preparing = null;
        CloudSyncStatus? sending = null;
        _rig.Converter.OnConvert = () =>
        {
            preparing = _rig.Service.Status;
            return Task.CompletedTask;
        };
        _rig.Transport.OnStage = () =>
        {
            sending = _rig.Service.Status;
            return Task.CompletedTask;
        };

        await SendAsync();

        Assert.NotNull(preparing);
        Assert.True(preparing.Busy);
        Assert.True(preparing.Preparing);
        Assert.Equal("a.mp3", preparing.Current);
        Assert.Equal(0, preparing.TotalBytes);

        Assert.NotNull(sending);
        Assert.True(sending.Busy);
        Assert.False(sending.Preparing);
        Assert.Equal("a.mp3", sending.Current);
        Assert.Equal(_rig.Converter.LastOutputBytes!.Length, sending.TotalBytes);

        Assert.False(_rig.Service.Status.Busy);
        Assert.False(_rig.Service.Status.Preparing);
    }

    [Fact]
    public async Task Stopping_part_way_through_leaves_no_copy_and_the_next_send_finishes_the_same_upload()
    {
        var path = Sound();
        _rig.Transport.OnStage = () =>
        {
            _rig.Service.Stop();
            return Task.CompletedTask;
        };

        Assert.True(await _rig.Service.SendAsync(CancellationToken.None));

        Assert.Equal("Stopped.", _rig.Service.Status.Message);
        Assert.False(_rig.Service.Status.Busy);
        Assert.Empty(Leftovers());
        Assert.Empty(_rig.Transport.Commits);
        var started = _rig.Journal.Find(path)!;
        Assert.Equal(CloudSyncState.Sending, started.State);

        // As after closing the app: the notes come back from the disk, and the file is converted again.
        _rig.Transport.OnStage = null;
        _rig.Restart();
        Assert.Equal(CloudSyncState.Sending, _rig.Journal.Find(path)!.State);
        await SendAsync();

        Assert.Equal(2, _rig.Converter.Converted.Count);
        var asset = Assert.Single(_rig.Api.Assets);
        Assert.Equal(CloudAssetState.Committed, asset.State);
        var finished = _rig.Journal.Find(path)!;
        Assert.Equal((CloudSyncState.Sent, started.AssetId), (finished.State, finished.AssetId));
        Assert.Equal(asset.AssetId, finished.AssetId);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_converted_file_is_sent_again_from_the_start_when_the_library_let_go_of_the_first_try()
    {
        var path = Sound();
        string? first = null;
        _rig.Transport.OnStage = () =>
        {
            if (first is null)
            {
                first = Assert.Single(_rig.Api.Assets).AssetId;
                _rig.Api.Remove(first);
            }

            return Task.CompletedTask;
        };

        await SendAsync();

        // The copy is made once and sent both times.
        Assert.Equal(2, _rig.Api.Starts);
        Assert.Single(_rig.Converter.Converted);
        var asset = Assert.Single(_rig.Api.Assets);
        Assert.NotEqual(first, asset.AssetId);
        Assert.Equal(CloudAssetState.Committed, asset.State);
        Assert.Equal(_rig.Converter.LastOutputBytes, _rig.Transport.Commits[^1].Content);
        Assert.Equal(1, _rig.Service.Status.Sent);
        var entry = _rig.Journal.Find(path)!;
        Assert.Equal((CloudSyncState.Sent, asset.AssetId), (entry.State, entry.AssetId));
        Assert.Empty(Leftovers());
    }
}
