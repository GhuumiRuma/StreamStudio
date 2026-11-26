using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

public sealed class MediaCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-cleanup-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task DeletesOnlyOldTmpAndUnreferencedMedia()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var referenced = "0123456789abcdef0123456789abcdef.png";
        var unreferenced = "11111111111111111111111111111111.png";
        var recent = "22222222222222222222222222222222.png";
        WriteOld(Path.Combine(paths.MediaDir, referenced));
        WriteOld(Path.Combine(paths.MediaDir, unreferenced));
        File.WriteAllText(Path.Combine(paths.MediaDir, recent), "x");
        WriteOld(Path.Combine(paths.MediaDir, "old.tmp"));
        WriteOld(Path.Combine(paths.MediaDir, "keep.txt"));
        var service = new FakeStudioService(new StudioState { Stickers = [new Sticker { MediaId = referenced }] }, null);
        await new MediaCleanupHostedService(paths, service, NullLogger<MediaCleanupHostedService>.Instance).StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => !File.Exists(Path.Combine(paths.MediaDir, "old.tmp")));
        Assert.True(File.Exists(Path.Combine(paths.MediaDir, referenced)));
        Assert.False(File.Exists(Path.Combine(paths.MediaDir, unreferenced)));
        Assert.True(File.Exists(Path.Combine(paths.MediaDir, recent)));
        Assert.False(File.Exists(Path.Combine(paths.MediaDir, "old.tmp")));
        Assert.True(File.Exists(Path.Combine(paths.MediaDir, "keep.txt")));
    }

    [Fact]
    public async Task LoadWarningDeletesOnlyTmpFiles()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var media = "33333333333333333333333333333333.png";
        WriteOld(Path.Combine(paths.MediaDir, media));
        WriteOld(Path.Combine(paths.MediaDir, "old.tmp"));
        var service = new FakeStudioService(StudioState.CreateDefault(), "damaged");
        await new MediaCleanupHostedService(paths, service, NullLogger<MediaCleanupHostedService>.Instance).StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => !File.Exists(Path.Combine(paths.MediaDir, "old.tmp")));
        Assert.True(File.Exists(Path.Combine(paths.MediaDir, media)));
        Assert.False(File.Exists(Path.Combine(paths.MediaDir, "old.tmp")));
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
    }

    private static void WriteOld(string path)
    {
        File.WriteAllText(path, "x");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-20));
    }

    private sealed class FakeStudioService(StudioState current, string? warning) : IStudioService
    {
        public Task<bool> FlushAndConfirmAsync() => Task.FromResult(false);
        public StudioState Current { get; } = current;
        public string? LoadWarning { get; } = warning;
        public event EventHandler<StudioChangedEventArgs>? Changed { add { } remove { } }
        public StudioState Update(string area, Action<StudioState> mutate) { mutate(Current); return Current; }
    }
}
