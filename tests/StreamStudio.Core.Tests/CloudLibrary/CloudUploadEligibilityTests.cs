using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudUploadEligibilityTests : IDisposable
{
    private const string OnlyFinished = "Only finished recordings and clips can be sent.";
    private const string NotSupported = "That kind of file isn't supported.";
    private const string DoesNotFit = "That file doesn't fit where it was chosen.";
    private const string StickerStaysHere = "The library doesn't keep WebM stickers, so this one stays on this PC.";

    private readonly CloudSyncRig _rig = new();
    private readonly CloudUploadEligibility _eligibility;

    public CloudUploadEligibilityTests() => _eligibility = new CloudUploadEligibility(_rig.Paths);

    public void Dispose() => _rig.Dispose();

    private string InMedia(string name, byte[] bytes) => _rig.Write(_rig.Paths.MediaDir, name, bytes);

    [Theory]
    [InlineData("mp3", "a.mp3", CloudAssetRole.Sound, CloudAssetKind.Audio, "audio/mpeg", "a.mp3")]
    [InlineData("mp3-frame", "a.mp3", CloudAssetRole.Sound, CloudAssetKind.Audio, "audio/mpeg", "a.mp3")]
    [InlineData("png", "a.png", CloudAssetRole.Artwork, CloudAssetKind.Image, "image/png", "a.png")]
    [InlineData("jpeg", "a.jpg", CloudAssetRole.Artwork, CloudAssetKind.Image, "image/jpeg", "a.jpg")]
    [InlineData("jpeg", "a.jpeg", CloudAssetRole.Artwork, CloudAssetKind.Image, "image/jpeg", "a.jpeg")]
    [InlineData("gif", "a.gif", CloudAssetRole.Artwork, CloudAssetKind.Image, "image/gif", "a.gif")]
    [InlineData("mp4", "a.mp4", CloudAssetRole.Artwork, CloudAssetKind.Video, "video/mp4", "a.mp4")]
    public void A_format_the_library_keeps_is_accepted_as_it_is(
        string sample, string file, CloudAssetRole role, CloudAssetKind kind, string mime, string name)
    {
        var bytes = CloudSampleFiles.Named(sample);
        var path = InMedia(file, bytes);

        var candidate = _eligibility.Check(path, role, out var problem);

        Assert.Null(problem);
        Assert.NotNull(candidate);
        Assert.Equal((Path.GetFullPath(path), kind, role, mime, name, CloudConversion.None),
            (candidate.Path, candidate.Kind, candidate.Role, candidate.MimeType, candidate.Name, candidate.Conversion));
        Assert.Equal((long)bytes.Length, candidate.Bytes);
    }

    [Theory]
    [InlineData("png", "a.jpeg", CloudAssetRole.Artwork, "a.png", "image/png", CloudConversion.None)]
    [InlineData("jpeg", "a.png", CloudAssetRole.Artwork, "a.jpg", "image/jpeg", CloudConversion.None)]
    [InlineData("gif", "a.jpg", CloudAssetRole.Artwork, "a.gif", "image/gif", CloudConversion.None)]
    [InlineData("jpeg", "photo.JPG", CloudAssetRole.Artwork, "photo.jpg", "image/jpeg", CloudConversion.None)]
    [InlineData("mp3", "a.wav", CloudAssetRole.Sound, "a.mp3", "audio/mpeg", CloudConversion.None)]
    [InlineData("wav", "a.mp3", CloudAssetRole.Sound, "a.mp3", "audio/mpeg", CloudConversion.SoundToMp3)]
    public void A_file_is_judged_by_what_it_holds_and_not_by_what_it_is_called(
        string sample, string file, CloudAssetRole role, string name, string mime, CloudConversion conversion)
    {
        var path = InMedia(file, CloudSampleFiles.Named(sample));

        var candidate = _eligibility.Check(path, role, out var problem);

        Assert.Null(problem);
        Assert.NotNull(candidate);
        Assert.Equal((name, mime, conversion), (candidate.Name, candidate.MimeType, candidate.Conversion));
    }

    [Theory]
    [InlineData("wav", "a.wav", CloudAssetRole.Sound, CloudConversion.SoundToMp3, CloudAssetKind.Audio, "audio/mpeg", "a.mp3")]
    [InlineData("ogg", "a.ogg", CloudAssetRole.Sound, CloudConversion.SoundToMp3, CloudAssetKind.Audio, "audio/mpeg", "a.mp3")]
    [InlineData("webp", "pic.webp", CloudAssetRole.Artwork, CloudConversion.WebpToPng, CloudAssetKind.Image, "image/png", "pic.png")]
    [InlineData("webp-animated", "anim.webp", CloudAssetRole.Artwork, CloudConversion.WebpToGif, CloudAssetKind.Image, "image/gif", "anim.gif")]
    public void A_format_the_library_does_not_keep_comes_back_with_the_conversion_it_needs(
        string sample, string file, CloudAssetRole role, CloudConversion conversion, CloudAssetKind kind, string mime, string name)
    {
        var bytes = CloudSampleFiles.Named(sample);
        var path = InMedia(file, bytes);

        var candidate = _eligibility.Check(path, role, out var problem);

        Assert.Null(problem);
        Assert.NotNull(candidate);
        Assert.Equal((conversion, kind, mime, name), (candidate.Conversion, candidate.Kind, candidate.MimeType, candidate.Name));
        // The path and size are still those of the file on this PC. They change once it has been converted.
        Assert.Equal((Path.GetFullPath(path), (long)bytes.Length), (candidate.Path, candidate.Bytes));
    }

    [Theory]
    [InlineData("sticker.webm")]
    [InlineData("sticker.png")]
    [InlineData("sticker")]
    public void A_WebM_sticker_is_turned_away_with_its_own_reason_whatever_it_is_called(string file)
    {
        var path = InMedia(file, CloudSampleFiles.Webm());

        var candidate = _eligibility.Check(path, CloudAssetRole.Artwork, out var problem);

        Assert.Null(candidate);
        Assert.Equal(StickerStaysHere, problem);
    }

    [Theory]
    [InlineData("VP8X", 0x02, CloudConversion.WebpToGif)]
    [InlineData("VP8X", 0x12, CloudConversion.WebpToGif)]
    [InlineData("VP8X", 0x10, CloudConversion.WebpToPng)]
    [InlineData("VP8X", 0x00, CloudConversion.WebpToPng)]
    [InlineData("VP8L", 0x02, CloudConversion.WebpToPng)]
    [InlineData("VP8 ", 0x02, CloudConversion.WebpToPng)]
    public void A_WebP_is_animated_only_when_its_extended_header_says_so(string chunk, int flags, CloudConversion expected)
    {
        var path = InMedia("a.webp", CloudSampleFiles.Webp(chunk, (byte)flags));

        var candidate = _eligibility.Check(path, CloudAssetRole.Artwork, out _);

        Assert.NotNull(candidate);
        Assert.Equal(expected, candidate.Conversion);
    }

    [Fact]
    public void A_WebP_too_short_to_have_a_flags_byte_is_a_still_picture()
    {
        var path = InMedia("a.webp", [.. "RIFF"u8, 0x1E, 0, 0, 0, .. "WEBPVP8X"u8]);

        var candidate = _eligibility.Check(path, CloudAssetRole.Artwork, out _);

        Assert.NotNull(candidate);
        Assert.Equal(CloudConversion.WebpToPng, candidate.Conversion);
    }

    [Fact]
    public void A_finished_recording_or_clip_in_its_own_folder_is_accepted_as_it_is()
    {
        var recording = _rig.Write(_rig.Paths.StreamRecordingsDir, "stream.mp4", CloudSampleFiles.Mp4());
        var clip = _rig.Write(_rig.Paths.StreamClipsDir, "moment.MP4", CloudSampleFiles.Mp4(1));

        var first = _eligibility.Check(recording, CloudAssetRole.Recording, out var firstProblem);
        var second = _eligibility.Check(clip, CloudAssetRole.Clip, out var secondProblem);

        Assert.Null(firstProblem);
        Assert.Null(secondProblem);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(("stream.mp4", CloudAssetKind.Video, "video/mp4", CloudConversion.None), (first.Name, first.Kind, first.MimeType, first.Conversion));
        Assert.Equal(("moment.mp4", CloudAssetRole.Clip), (second.Name, second.Role));
    }

    [Fact]
    public void Video_is_only_sent_from_the_folders_recordings_and_clips_are_saved_in()
    {
        var elsewhere = InMedia("stream.mp4", CloudSampleFiles.Mp4());
        var clipOutsideItsFolder = _rig.Write(_rig.Paths.StreamRecordingsDir, "moment.mp4", CloudSampleFiles.Mp4(1));
        var notAnMp4 = _rig.Write(_rig.Paths.StreamRecordingsDir, "stream.mkv", CloudSampleFiles.Mp4(2));

        Assert.Null(_eligibility.Check(elsewhere, CloudAssetRole.Recording, out var first));
        Assert.Null(_eligibility.Check(clipOutsideItsFolder, CloudAssetRole.Clip, out var second));
        Assert.Null(_eligibility.Check(notAnMp4, CloudAssetRole.Recording, out var third));

        Assert.Equal(OnlyFinished, first);
        Assert.Equal(OnlyFinished, second);
        Assert.Equal(OnlyFinished, third);
    }

    [Fact]
    public void A_recording_is_sent_exactly_as_it_was_made_and_never_converted()
    {
        var webm = _rig.Write(_rig.Paths.StreamRecordingsDir, "a.mp4", CloudSampleFiles.Webm());
        var wav = _rig.Write(_rig.Paths.StreamClipsDir, "b.mp4", CloudSampleFiles.Wav());

        Assert.Null(_eligibility.Check(webm, CloudAssetRole.Recording, out var first));
        Assert.Null(_eligibility.Check(wav, CloudAssetRole.Clip, out var second));

        Assert.Equal(NotSupported, first);
        Assert.Equal(NotSupported, second);
    }

    [Fact]
    public void A_recording_that_is_not_video_does_not_fit()
    {
        var path = _rig.Write(_rig.Paths.StreamRecordingsDir, "a.mp4", CloudSampleFiles.Mp3());

        Assert.Null(_eligibility.Check(path, CloudAssetRole.Recording, out var problem));

        Assert.Equal(DoesNotFit, problem);
    }

    [Theory]
    [InlineData("png", "a.png", CloudAssetRole.Sound)]
    [InlineData("mp4", "a.mp4", CloudAssetRole.Sound)]
    [InlineData("mp3", "a.mp3", CloudAssetRole.Artwork)]
    [InlineData("wav", "a.wav", CloudAssetRole.Artwork)]
    public void A_file_that_does_not_fit_where_it_was_chosen_is_turned_away(string sample, string file, CloudAssetRole role)
    {
        var path = InMedia(file, CloudSampleFiles.Named(sample));

        Assert.Null(_eligibility.Check(path, role, out var problem));

        Assert.Equal(DoesNotFit, problem);
    }

    [Fact]
    public void A_file_that_is_not_there_is_not_available()
    {
        Assert.Null(_eligibility.Check(Path.Combine(_rig.Paths.MediaDir, "gone.mp3"), CloudAssetRole.Sound, out var problem));

        Assert.Equal("That file isn't available.", problem);
    }

    [Fact]
    public void A_folder_is_not_a_file()
    {
        Directory.CreateDirectory(_rig.Paths.MediaDir);

        Assert.Null(_eligibility.Check(_rig.Paths.MediaDir, CloudAssetRole.Sound, out var problem));

        Assert.Equal("That file isn't available.", problem);
    }

    [Fact]
    public void An_empty_file_is_turned_away()
    {
        var path = InMedia("a.mp3", []);

        Assert.Null(_eligibility.Check(path, CloudAssetRole.Sound, out var problem));

        Assert.Equal("That file is empty or too large.", problem);
    }

    [Fact]
    public void A_file_that_is_not_what_its_name_says_is_turned_away()
    {
        var text = InMedia("a.png", "not really a picture"u8.ToArray());
        var aac = InMedia("b.mp3", CloudSampleFiles.Aac());
        var layerTwo = InMedia("c.mp3", CloudSampleFiles.Mp2Frame());

        Assert.Null(_eligibility.Check(text, CloudAssetRole.Artwork, out var first));
        Assert.Null(_eligibility.Check(aac, CloudAssetRole.Sound, out var second));
        Assert.Null(_eligibility.Check(layerTwo, CloudAssetRole.Sound, out var third));

        Assert.Equal(NotSupported, first);
        Assert.Equal(NotSupported, second);
        Assert.Equal(NotSupported, third);
    }

    [Fact]
    public void A_link_is_not_trusted()
    {
        var real = InMedia("real.mp3", CloudSampleFiles.Mp3());
        var link = Path.Combine(_rig.Paths.MediaDir, "link.mp3");
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This PC doesn't let tests make links.");
        }

        Assert.Null(_eligibility.Check(link, CloudAssetRole.Sound, out var problem));
        Assert.NotNull(_eligibility.Check(real, CloudAssetRole.Sound, out _));

        Assert.Equal("That file isn't available.", problem);
    }

    [Fact]
    public void A_file_still_being_written_is_turned_away_even_when_the_writer_lets_others_read()
    {
        var path = _rig.Write(_rig.Paths.StreamRecordingsDir, "live.mp4", CloudSampleFiles.Mp4());
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);

        Assert.Null(_eligibility.Check(path, CloudAssetRole.Recording, out var problem));

        Assert.Equal(CloudUploadEligibility.StillWriting, problem);
    }

    [Fact]
    public void A_file_that_is_only_being_played_is_still_accepted()
    {
        var path = _rig.Write(_rig.Paths.StreamRecordingsDir, "done.mp4", CloudSampleFiles.Mp4());
        using var player = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        var candidate = _eligibility.Check(path, CloudAssetRole.Recording, out var problem);

        Assert.Null(problem);
        Assert.NotNull(candidate);
    }

    [Theory]
    [InlineData("mp4", CloudAssetKind.Video, "video/mp4")]
    [InlineData("webm", CloudAssetKind.Video, "video/webm")]
    [InlineData("mp3", CloudAssetKind.Audio, "audio/mpeg")]
    [InlineData("mp3-frame", CloudAssetKind.Audio, "audio/mpeg")]
    [InlineData("wav", CloudAssetKind.Audio, "audio/wav")]
    [InlineData("ogg", CloudAssetKind.Audio, "audio/ogg")]
    [InlineData("png", CloudAssetKind.Image, "image/png")]
    [InlineData("jpeg", CloudAssetKind.Image, "image/jpeg")]
    [InlineData("gif", CloudAssetKind.Image, "image/gif")]
    [InlineData("webp", CloudAssetKind.Image, "image/webp")]
    [InlineData("webp-animated", CloudAssetKind.Image, "image/webp")]
    public void The_first_bytes_say_what_a_file_is(string sample, CloudAssetKind kind, string mime) =>
        Assert.Equal((kind, mime), CloudUploadEligibility.Sniff(CloudSampleFiles.Named(sample)));

    [Theory]
    [InlineData(0xFB)] // MPEG 1
    [InlineData(0xFA)] // MPEG 1, with a checksum
    [InlineData(0xF3)] // MPEG 2
    [InlineData(0xE3)] // MPEG 2.5
    public void A_frame_header_that_says_layer_three_is_an_mp3(int second) =>
        Assert.Equal((CloudAssetKind.Audio, "audio/mpeg"), CloudUploadEligibility.Sniff([0xFF, (byte)second, 0x90, 0x00]));

    [Theory]
    [InlineData(0xFF)] // layer I
    [InlineData(0xFD)] // layer II
    [InlineData(0xF9)] // AAC, which has zeros where the layer goes
    [InlineData(0xF1)] // AAC
    [InlineData(0xEB)] // a version that doesn't exist
    public void A_frame_header_that_says_anything_but_layer_three_is_not_an_mp3(int second) =>
        Assert.Null(CloudUploadEligibility.Sniff([0xFF, (byte)second, 0x90, 0x00]));

    [Fact]
    public void Bytes_that_are_not_a_format_we_know_are_not_recognised()
    {
        Assert.Null(CloudUploadEligibility.Sniff([]));
        Assert.Null(CloudUploadEligibility.Sniff("just some words"u8));
        Assert.Null(CloudUploadEligibility.Sniff("RIFF\0\0\0\0AVI LIST"u8));
        Assert.Null(CloudUploadEligibility.Sniff(CloudSampleFiles.Aac()));
        Assert.Null(CloudUploadEligibility.Sniff(CloudSampleFiles.Mp4()[..11]));
    }
}
