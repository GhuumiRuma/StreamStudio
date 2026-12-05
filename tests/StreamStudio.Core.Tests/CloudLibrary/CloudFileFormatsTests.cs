using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudFileFormatsTests
{
    [Theory]
    [InlineData(CloudAssetKind.Video, "video/mp4", true)]
    [InlineData(CloudAssetKind.Video, "video/webm", false)]
    [InlineData(CloudAssetKind.Video, "audio/mpeg", false)]
    [InlineData(CloudAssetKind.Video, null, false)]
    [InlineData(CloudAssetKind.Audio, "audio/mpeg", true)]
    [InlineData(CloudAssetKind.Audio, "audio/wav", false)]
    [InlineData(CloudAssetKind.Audio, "audio/ogg", false)]
    [InlineData(CloudAssetKind.Audio, "video/mp4", false)]
    [InlineData(CloudAssetKind.Image, "image/png", true)]
    [InlineData(CloudAssetKind.Image, "image/jpeg", true)]
    [InlineData(CloudAssetKind.Image, "image/gif", true)]
    [InlineData(CloudAssetKind.Image, "image/webp", false)]
    [InlineData(CloudAssetKind.Image, "audio/mpeg", false)]
    [InlineData((CloudAssetKind)99, "video/mp4", false)]
    public void Each_kind_keeps_only_its_own_formats(CloudAssetKind kind, string? mime, bool allowed) =>
        Assert.Equal(allowed, CloudFileFormats.IsAllowed(kind, mime));

    [Theory]
    [InlineData("mp4", "video/mp4")]
    [InlineData(".MP4", "video/mp4")]
    [InlineData("mp3", "audio/mpeg")]
    [InlineData(".png", "image/png")]
    [InlineData("jpg", "image/jpeg")]
    [InlineData(".JPEG", "image/jpeg")]
    [InlineData("gif", "image/gif")]
    [InlineData("webm", null)]
    [InlineData("wav", null)]
    [InlineData("ogg", null)]
    [InlineData("webp", null)]
    [InlineData("", null)]
    [InlineData(".", null)]
    [InlineData(null, null)]
    public void An_extension_stands_for_the_format_it_names(string? extension, string? mime) =>
        Assert.Equal(mime, CloudFileFormats.MimeForExtension(extension));

    [Theory]
    [InlineData("video/mp4", ".mp4")]
    [InlineData("audio/mpeg", ".mp3")]
    [InlineData("image/png", ".png")]
    [InlineData("image/jpeg", ".jpg")]
    [InlineData("image/gif", ".gif")]
    [InlineData("video/webm", null)]
    [InlineData("audio/wav", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_format_is_stored_under_its_own_extension(string? mime, string? extension) =>
        Assert.Equal(extension, CloudFileFormats.ExtensionFor(mime));

    [Theory]
    [InlineData("video/mp4")]
    [InlineData("audio/mpeg")]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/gif")]
    public void A_stored_extension_names_the_format_it_came_from(string mime) =>
        Assert.Equal(mime, CloudFileFormats.MimeForExtension(CloudFileFormats.ExtensionFor(mime)));

    [Theory]
    [InlineData("a.mp4", "video/mp4", true)]
    [InlineData("A.MP4", "video/mp4", true)]
    [InlineData("a.jpg", "image/jpeg", true)]
    [InlineData("a.jpeg", "image/jpeg", true)]
    [InlineData("a.png", "image/jpeg", false)]
    [InlineData("a.webm", "video/mp4", false)]
    [InlineData("a", "video/mp4", false)]
    [InlineData("a.mp4", null, false)]
    [InlineData(null, "video/mp4", false)]
    public void A_name_matches_a_format_by_its_extension(string? name, string? mime, bool matches) =>
        Assert.Equal(matches, CloudFileFormats.NameMatches(name, mime));

    [Theory]
    [InlineData("Fight night.webm", "video/mp4", "Fight night.mp4")]
    [InlineData("sticker.webm", "video/mp4", "sticker.mp4")]
    [InlineData("anim.webp", "image/gif", "anim.gif")]
    [InlineData("pic.webp", "image/png", "pic.png")]
    [InlineData("a.ogg", "audio/mpeg", "a.mp3")]
    [InlineData("a.wav", "audio/mpeg", "a.mp3")]
    [InlineData("a.mp3", "audio/mpeg", "a.mp3")]
    [InlineData("photo.JPG", "image/jpeg", "photo.jpg")]
    [InlineData("photo.jpeg", "image/jpeg", "photo.jpeg")]
    [InlineData("photo.png", "image/jpeg", "photo.jpg")]
    [InlineData("Stream 2026.MP4", "video/mp4", "Stream 2026.mp4")]
    [InlineData("v1.2 final", "video/mp4", "v1.2 final.mp4")]
    [InlineData("song", "audio/mpeg", "song.mp3")]
    [InlineData("  spaced  .gif", "image/gif", "spaced.gif")]
    [InlineData(".mp4", "video/mp4", "file.mp4")]
    [InlineData("  .png", "image/png", "file.png")]
    public void A_name_gets_the_extension_its_format_needs(string fileName, string mime, string expected) =>
        Assert.Equal(expected, CloudFileFormats.NameFor(fileName, mime));

    [Fact]
    public void A_name_that_just_fits_is_left_alone_and_one_character_more_is_cut()
    {
        var fits = new string('a', CloudLibraryRules.MaxNameLength - ".mp3".Length);

        Assert.Equal(fits + ".mp3", CloudFileFormats.NameFor(fits + ".wav", "audio/mpeg"));
        Assert.Equal(fits + ".mp3", CloudFileFormats.NameFor(fits + "a.wav", "audio/mpeg"));
        Assert.Equal(CloudLibraryRules.MaxNameLength, CloudFileFormats.NameFor(fits + "a.wav", "audio/mpeg").Length);
    }

    [Fact]
    public void A_name_is_never_cut_through_the_middle_of_a_character()
    {
        // The emoji is two characters long, and the cut would land between them.
        var stem = new string('a', 195) + "\U0001F600" + "tail";

        var name = CloudFileFormats.NameFor(stem + ".mp3", "audio/mpeg");

        Assert.Equal(new string('a', 195) + ".mp3", name);
    }

    [Theory]
    [InlineData("video/mp4")]
    [InlineData("audio/mpeg")]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/gif")]
    public void A_name_always_matches_the_format_it_was_made_for_and_fits_the_limit(string mime)
    {
        foreach (var file in new[] { "a.webm", "b", "c.JPG", ".mp4", "d.2.3", new string('x', 500) + ".png" })
        {
            var name = CloudFileFormats.NameFor(file, mime);

            Assert.True(CloudFileFormats.NameMatches(name, mime), name);
            Assert.InRange(name.Length, 1, CloudLibraryRules.MaxNameLength);
        }
    }
}
