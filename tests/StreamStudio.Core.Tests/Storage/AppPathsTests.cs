using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Storage;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-paths-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void StreamStudioDataRootKeepsThePortableLayout()
    {
        var paths = AppPaths.ForRoot(_root);

        Assert.Equal(Path.Combine(_root, "roaming"), paths.RoamingRoot);
        Assert.Equal(Path.Combine(_root, "local"), paths.LocalRoot);
        Assert.Equal(Path.Combine(_root, "local", "tools"), paths.ToolsDir);
        Assert.Empty(paths.LegacyLocalRoots);
    }

    [Fact]
    public void VelopackInstallKeepsMachineDataBesideTheInstallRoot()
    {
        var installRoot = Path.Combine(_root, "StreamStudio");
        var paths = AppPaths.ForVelopackRoot(installRoot, Path.Combine(_root, "roaming"));

        Assert.Equal(Path.Combine(_root, "StreamStudioData"), paths.LocalRoot);
        Assert.Equal(Path.Combine(_root, "StreamStudioData", "tools"), paths.ToolsDir);
        Assert.Equal([installRoot], paths.LegacyLocalRoots);
    }

    [Fact]
    public void EnsureCreatedCreatesAllLocalDataFolders()
    {
        var paths = AppPaths.ForVelopackRoot(Path.Combine(_root, "SSUpdateTest040"), Path.Combine(_root, "roaming"));

        paths.EnsureCreated();

        Assert.True(Directory.Exists(paths.EngineCacheDir));
        Assert.True(Directory.Exists(paths.ToolsDir));
        Assert.True(Directory.Exists(paths.LogsDir));
        Assert.True(Directory.Exists(paths.RuntimeDir));
        Assert.True(Directory.Exists(paths.WebViewDataDir));
        Assert.True(Directory.Exists(paths.RecordingLibraryDir));
    }

    [Fact]
    public void MyRecordingsIsKeptInTheRoamingFolderAwayFromEverythingThatIsCleanedUp()
    {
        var paths = AppPaths.ForRoot(_root);

        Assert.Equal(Path.Combine(_root, "roaming", "recordings"), paths.RecordingLibraryDir);
        Assert.Equal(Path.Combine(_root, "roaming", "recordings", "library.json"), paths.RecordingLibraryIndexFile);
        Assert.Equal(Path.Combine(_root, "local", "runtime", "recordings"), paths.RecordingTempDir);

        Assert.False(IsInside(paths.RecordingLibraryDir, paths.MediaDir));
        Assert.False(IsInside(paths.MediaDir, paths.RecordingLibraryDir));
        Assert.False(IsInside(paths.RecordingLibraryDir, paths.RuntimeDir));
        Assert.False(IsInside(paths.RecordingTempDir, paths.RecordingLibraryDir));
        Assert.True(IsInside(paths.RecordingTempDir, paths.RuntimeDir));
    }

    [Fact]
    public void MyRecordingsStaysWithHerOtherDataWhenTheAppIsInstalledOrUpdated()
    {
        var roaming = Path.Combine(_root, "roaming");
        var paths = AppPaths.ForVelopackRoot(Path.Combine(_root, "StreamStudio"), roaming);

        Assert.Equal(Path.Combine(roaming, "recordings"), paths.RecordingLibraryDir);
        Assert.False(IsInside(paths.RecordingLibraryDir, paths.LocalRoot));
        Assert.False(IsInside(paths.RecordingLibraryDir, paths.LegacyLocalRoots[0]));
        Assert.Equal(Path.Combine(_root, "StreamStudioData", "runtime", "recordings"), paths.RecordingTempDir);
    }

    [Fact]
    public void EnsureCreatedLeavesWhatIsAlreadyInMyRecordingsAlone()
    {
        var paths = AppPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RecordingLibraryDir);
        var file = Path.Combine(paths.RecordingLibraryDir, "library.json");
        File.WriteAllText(file, "{}");

        paths.EnsureCreated();
        paths.EnsureCreated();

        Assert.Equal("{}", File.ReadAllText(file));
    }

    private static bool IsInside(string path, string folder)
    {
        var inner = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var outer = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return inner.StartsWith(outer, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
