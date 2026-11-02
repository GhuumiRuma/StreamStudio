using StreamStudio.Core.Presentation.Engine;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Presentation.Engine;

public sealed class WelcomeImportDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss040-wording-detect-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void FindsObsScenesWithExistenceChecksOnly()
    {
        var scenes = Path.Combine(_root, "appdata", "obs-studio", "basic", "scenes");
        Directory.CreateDirectory(scenes);
        File.WriteAllText(Path.Combine(scenes, "Untitled.json"), "not parsed by the welcome check");

        var found = WelcomeImportDetector.Detect(Env(Path.Combine(_root, "appdata")));

        Assert.True(found.Obs);
        Assert.False(found.Streamlabs);
    }

    [Fact]
    public void FindsStreamlabsCollectionOnlyWhenManifestAndCollectionExist()
    {
        var collections = Path.Combine(_root, "appdata", "slobs-client", "SceneCollections");
        Directory.CreateDirectory(collections);
        File.WriteAllText(Path.Combine(collections, "manifest.json"), "not parsed by the welcome check");
        File.WriteAllText(Path.Combine(collections, "collection-1.json"), "not parsed by the welcome check");

        var found = WelcomeImportDetector.Detect(Env(Path.Combine(_root, "appdata")));

        Assert.False(found.Obs);
        Assert.True(found.Streamlabs);
    }

    [Fact]
    public void DataRootTestRunsDoNotProbeRealAppData()
    {
        var appData = Path.Combine(_root, "appdata");
        Directory.CreateDirectory(Path.Combine(appData, "obs-studio", "basic", "scenes"));
        File.WriteAllText(Path.Combine(appData, "obs-studio", "basic", "scenes", "Untitled.json"), "{}");

        var found = WelcomeImportDetector.Detect(name => name == "APPDATA" ? appData : name == AppPaths.DataRootVariable ? Path.Combine(_root, "data") : null);

        Assert.False(found.Obs);
        Assert.False(found.Streamlabs);
    }

    private static Func<string, string?> Env(string appData) => name => name == "APPDATA" ? appData : null;
}
