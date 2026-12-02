using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>
/// A real My recordings, working on real files in a folder made for one test. The clock is made up, the log is kept,
/// and there are helpers for putting sound files where a test needs them. The folder is removed afterwards.
/// </summary>
internal sealed class LibraryRig : IDisposable
{
    /// <summary>The right shape for an id, but not one Stream Studio ever made.</summary>
    public const string SomeId = "0123456789abcdef0123456789abcdef";

    /// <summary>Not an id Stream Studio makes: it has capital letters.</summary>
    public const string UpperId = "0123456789ABCDEF0123456789ABCDEF";

    public static readonly DateTimeOffset Start = new(2025, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public LibraryRig()
    {
        Root = Path.Combine(Path.GetTempPath(), "ss-library-root-" + Guid.NewGuid().ToString("N"));
        Sources = Path.Combine(Root, "sources");
        Directory.CreateDirectory(Sources);
        Paths = AppPaths.ForRoot(Root);
        Time = new FakeTimeProvider(Start);
        Log = new CaptureLogger<RecordingLibrary>();
        Library = new RecordingLibrary(Paths, Time, Log);
    }

    public string Root { get; }

    /// <summary>Where her own sound files are, outside My recordings.</summary>
    public string Sources { get; }

    public AppPaths Paths { get; }

    public FakeTimeProvider Time { get; }

    public CaptureLogger<RecordingLibrary> Log { get; }

    public RecordingLibrary Library { get; }

    /// <summary>My recordings' own folder.</summary>
    public string Folder => Paths.RecordingLibraryDir;

    /// <summary>The list on the drive.</summary>
    public string Index => Paths.RecordingLibraryIndexFile;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Another My recordings on the same folder, as when the app is closed and opened again. It hasn't read the folder yet.</summary>
    public RecordingLibrary Restart(int maxRecordings = 2000, long maxPlayableBytes = 64L * 1024 * 1024) =>
        new(Paths, Time, Log) { MaxRecordings = maxRecordings, MaxPlayableBytes = maxPlayableBytes };

    /// <summary><see cref="Restart"/>, and it has read the folder.</summary>
    public async Task<RecordingLibrary> RestartAsync(int maxRecordings = 2000, long maxPlayableBytes = 64L * 1024 * 1024)
    {
        var library = Restart(maxRecordings, maxPlayableBytes);
        await library.PrepareAsync();
        return library;
    }

    /// <summary>Puts a file of her own outside My recordings.</summary>
    public string Source(string fileName, byte[] bytes)
    {
        var path = Path.Combine(Sources, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Puts a file straight into My recordings' folder, the way a leftover or a stray would be.</summary>
    public string Place(string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Keeps a new recorder-made sound under <paramref name="name"/>, and checks that it worked.</summary>
    public async Task<SavedRecording> KeepAsync(string name, double seconds = 0.5, double hz = 440, IRecordingLibrary? library = null)
    {
        var path = Source(NewId() + ".wav", TestSounds.Wav(seconds, hz));
        var result = await (library ?? Library).AddAsync(path, name);
        Assert.True(result.Ok, $"Keeping a sound failed: {result.Problem}");
        Assert.NotNull(result.Recording);
        return result.Recording!;
    }

    /// <summary>Where a kept sound's file is.</summary>
    public string Master(SavedRecording recording) => Path.Combine(Folder, recording.Id + "." + recording.Format);

    public static string[] Names(IRecordingLibrary library) => [.. library.List().Select(r => r.Name)];

    /// <summary>Counts every <see cref="StreamStudio.Core.Common.INotifyChanged.Changed"/> the library raises.</summary>
    public static ChangeCounter Watch(IRecordingLibrary library)
    {
        var counter = new ChangeCounter();
        library.Changed += (_, _) => counter.Hit();
        return counter;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>How many times something was announced, safe to count from any thread.</summary>
internal sealed class ChangeCounter
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Hit() => Interlocked.Increment(ref _count);
}
