using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>The note of which OBS Stream Studio opened, kept so a Stream Studio that crashed still knows after it starts again.</summary>
public sealed class ObsOwnershipTests : IDisposable
{
    private static readonly ProcessIdentity Opened = new(4242, new DateTime(2025, 10, 9, 18, 19, 0, DateTimeKind.Utc), @"C:\Program Files\obs-studio\bin\64bit\obs64.exe");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-obs-ownership-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void RemembersWhichObsStreamStudioOpenedAfterItStartsAgain()
    {
        var paths = AppPaths.ForRoot(_root);
        var first = Create(paths);
        Assert.Null(first.Owned);

        first.Remember(Opened);

        Assert.Equal(Path.Combine(paths.RuntimeDir, FileObsOwnership.FileName), first.MarkerPath);
        Assert.True(File.Exists(first.MarkerPath));
        var again = Create(paths).Owned;
        Assert.Equal(Opened, again);
        Assert.True(Opened.IsSameProcessAs(again));

        Create(paths).Remember(null);
        Assert.False(File.Exists(first.MarkerPath));
        Assert.Null(Create(paths).Owned);
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("no process id")]
    [InlineData("no program")]
    public void IgnoresANoteItCannotTrust(string kind)
    {
        var paths = AppPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RuntimeDir);
        var content = kind switch
        {
            "damaged" => "{ \"processId\": 42",
            "no process id" => JsonSerializer.Serialize(Opened with { ProcessId = 0 }, StudioJson.File),
            _ => JsonSerializer.Serialize(Opened with { ExecutablePath = " " }, StudioJson.File),
        };
        File.WriteAllText(Path.Combine(paths.RuntimeDir, FileObsOwnership.FileName), content);

        Assert.Null(Create(paths).Owned);
    }

    private static FileObsOwnership Create(AppPaths paths) => new(paths, NullLogger<FileObsOwnership>.Instance);
}
