using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

public sealed class MediaLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-media-" + Guid.NewGuid().ToString("N"));
    private AppPaths Paths => AppPaths.ForRoot(_root);
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task SniffsSupportedTypes(byte[] bytes, MediaKind kind, int? width, int? height)
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        var result = await library.ImportAsync(new MemoryStream(bytes), "whatever.bin", kind);
        Assert.True(result.Success, result.Error);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(width, result.Width);
        Assert.Equal(height, result.Height);
        Assert.NotNull(library.GetPath(result.MediaId));
    }

    public static IEnumerable<object?[]> Samples()
    {
        yield return [new byte[] { (byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, 0, 0 }, MediaKind.Audio, null, null];
        yield return [Concat(Ascii("RIFF"), new byte[4], Ascii("WAVEfmt ")), MediaKind.Audio, null, null];
        yield return [Ascii("OggS0000"), MediaKind.Audio, null, null];
        yield return [Concat(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }, new byte[] { 0, 0, 0, 13 }, Ascii("IHDR"), Be(12), Be(34)), MediaKind.Image, 12, 34];
        yield return [Concat(Ascii("GIF89a"), new byte[] { 7, 0, 9, 0 }), MediaKind.Image, 7, 9];
        yield return [new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 5, 0, 6, 3, 1, 0, 0 }, MediaKind.Image, 6, 5];
        yield return [Concat(Ascii("RIFF"), new byte[4], Ascii("WEBPVP8X"), new byte[8], new byte[] { 2, 0, 0, 3, 0, 0 }), MediaKind.Image, 3, 4];
        yield return [Concat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, Ascii("xxxxwebm")), MediaKind.Video, null, null];
    }

    [Fact]
    public async Task RejectsUnsupportedMismatchSizeAndTraversal()
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        Assert.Contains("supported", (await library.ImportAsync(new MemoryStream(Ascii("<svg></svg>")), "x.svg")).Error);
        var imageBytes = Assert.IsType<byte[]>(Samples().Skip(3).First()[0]);
        Assert.Contains("picture", (await library.ImportAsync(new MemoryStream(imageBytes), "x.mp3", MediaKind.Audio)).Error);
        var tooBig = new byte[IMediaLibrary.MaxAudioBytes + 1];
        Assert.Contains("too big", (await library.ImportAsync(new MemoryStream(tooBig), "x.mp3", MediaKind.Audio)).Error);
        Assert.Null(library.GetPath("..\\secrets.dat"));
    }

    [Fact]
    public void MediaReferencesFindsUsedIds()
    {
        var id = "0123456789abcdef0123456789abcdef.png";
        var state = new StudioState { Stickers = [new Sticker { MediaId = id }], Screens = [new Screen { Background = new ScreenBackground { MediaId = id } }] };
        Assert.Contains(id, MediaReferences.ReferencedIds(state));
    }

    [Fact]
    public void MediaReferencesCopeWithMissingAlertSettingsAndEmptyRules()
    {
        var id = MediaIds.New(".png");
        var state = new StudioState { Alerts = null!, Stickers = [new Sticker { MediaId = id }] };
        Assert.Equal([id], MediaReferences.ReferencedIds(state));

        state.Alerts = new AlertSettings { Rules = null! };
        Assert.Equal([id], MediaReferences.ReferencedIds(state));

        state.Alerts = new AlertSettings { Rules = [null!, new AlertRule { Kind = AlertKind.Follow, SoundMediaId = " ", ImageMediaId = "not-a-media-id" }] };
        Assert.Equal([id], MediaReferences.ReferencedIds(state));
    }

    private static byte[] Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text);
    private static byte[] Be(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    private static byte[] Concat(params byte[][] chunks) => chunks.SelectMany(c => c).ToArray();
}


