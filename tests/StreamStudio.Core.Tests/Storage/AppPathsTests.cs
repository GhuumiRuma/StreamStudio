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
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
