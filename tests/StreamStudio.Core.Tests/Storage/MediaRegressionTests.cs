using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

public sealed class MediaRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-media-reg-" + Guid.NewGuid().ToString("N"));
    private AppPaths Paths => AppPaths.ForRoot(_root);
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task RejectsAdtsAndUnsupportedTypesWithExactMessage()
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        const string message = "That file type isn't supported. Sounds can be MP3, WAV or OGG; stickers can be PNG, JPG, GIF, WebP or WebM.";
        Assert.Equal(message, (await library.ImportAsync(new MemoryStream([0xFF, 0xF1, 0x50, 0x80]), "aac.aac")).Error);
        Assert.Equal(message, (await library.ImportAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<html></html>")), "x.html")).Error);
        Assert.Equal(message, (await library.ImportAsync(new MemoryStream([0x4D, 0x5A, 0, 0]), "x.exe")).Error);
    }

    [Fact]
    public async Task WrongExtensionSniffsAndWebmIsVisualSticker()
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        var png = MediaLibraryTests.Samples().Skip(3).First()[0] as byte[] ?? throw new InvalidOperationException();
        var image = await library.ImportAsync(new MemoryStream(png), "sound.mp3", MediaKind.Image);
        Assert.True(image.Success, image.Error);
        var webm = MediaLibraryTests.Samples().Last()[0] as byte[] ?? throw new InvalidOperationException();
        var visual = await library.ImportAsync(new MemoryStream(webm), "sticker.png", MediaKind.Image);
        Assert.True(visual.Success, visual.Error);
        Assert.Equal(MediaKind.Video, visual.Kind);
    }

    [Fact]
    public async Task EmptyMissingLockedAndTraversalAreFriendly()
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        Assert.Contains("empty", (await library.ImportAsync(new MemoryStream(), "x.mp3")).Error);
        Assert.Contains("find", (await library.ImportFileAsync(Path.Combine(_root, "missing.mp3"))).Error);
        var locked = Path.Combine(_root, "locked.mp3");
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(locked, [(byte)'I', (byte)'D', (byte)'3']);
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Contains("in use", (await library.ImportFileAsync(locked)).Error);
        Assert.Null(library.GetPath("not-a-media-id"));
        Assert.Null(library.GetPath("..\\..\\x.png"));
    }

    [Fact]
    public async Task CancelRemovesTemporaryFile()
    {
        var paths = Paths; paths.EnsureCreated();
        var library = new MediaLibrary(paths, NullLogger<MediaLibrary>.Instance);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ImportAsync(new SlowStream(), "x.mp3", MediaKind.Audio, cts.Token));
        Assert.Empty(Directory.EnumerateFiles(paths.MediaDir, "*.tmp"));
    }

    private sealed class SlowStream : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromCanceled<int>(cancellationToken);
    }
}

