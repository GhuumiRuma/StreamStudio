using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Settings;

public sealed class SettingsServiceRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-reg-" + Guid.NewGuid().ToString("N"));
    private AppPaths Paths => AppPaths.ForRoot(_root);
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void MissingFileLoadsDefaultsWithoutWarning()
    {
        var paths = Paths; paths.EnsureCreated();
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        Assert.Null(service.LoadWarning);
        Assert.Equal(6, service.Current.Destinations.Count);
    }


    [Fact]
    public void BrandNewInstallUsesBuiltInEngine()
    {
        var paths = Paths; paths.EnsureCreated();

        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);

        Assert.Equal(VideoEngineKind.BuiltIn, service.Current.VideoEngine);
    }

    [Theory]
    [InlineData(VideoEngineKind.OwnObs)]
    [InlineData(VideoEngineKind.BuiltIn)]
    public void ExistingVideoEngineChoiceIsKept(VideoEngineKind engine)
    {
        var paths = Paths; paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, $"{{\"schemaVersion\":1,\"videoEngine\":\"{(engine == VideoEngineKind.OwnObs ? "ownObs" : "builtIn")}\"}}");

        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);

        Assert.Equal(engine, service.Current.VideoEngine);
    }

    [Fact]
    public void OldSettingsFileWithoutVideoEngineKeepsOwnObsDefault()
    {
        var paths = Paths; paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, "{\"schemaVersion\":1,\"firstRunCompleted\":true}");

        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);

        Assert.Null(service.Current.VideoEngine);
        Assert.False(service.Current.UsesBuiltInEngine());
    }

    [Fact]
    public void NewerSchemaLoadsBestEffortWithWarning()
    {
        var paths = Paths; paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, "{\"schemaVersion\":999,\"overlay\":{\"port\":17646}}");
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        Assert.Contains("newer version", service.LoadWarning);
        Assert.Equal(17646, service.Current.Overlay.Port);
    }

    [Fact]
    public void ChangedSeesPublishedSnapshotAndCanUpdateAgain()
    {
        var paths = Paths; paths.EnsureCreated();
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var nested = false;
        service.Changed += (_, _) =>
        {
            Assert.True(service.Current.FirstRunCompleted);
            if (!nested)
            {
                nested = true;
                service.Update(s => s.CloseWindow = CloseWindowAction.Tray);
            }
        };
        service.Update(s => s.FirstRunCompleted = true);
        Assert.Equal(CloseWindowAction.Tray, service.Current.CloseWindow);
    }

    [Fact]
    public async Task ParallelUpdatesDoNotLoseChanges()
    {
        var paths = Paths; paths.EnsureCreated();
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => service.Update(s => s.Relay.ObsAudioBitrateKbps++))));
        Assert.Equal(210, service.Current.Relay.ObsAudioBitrateKbps);
    }

    [Fact]
    public void SaveFailureKeepsMemoryAndNextUpdateSavesBackup()
    {
        var paths = Paths; paths.EnsureCreated();
        Directory.CreateDirectory(paths.SettingsFile);
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        service.Update(s => s.FirstRunCompleted = true);
        Assert.True(service.Current.FirstRunCompleted);
        Directory.Delete(paths.SettingsFile);
        service.Update(s => s.CloseToTrayHintShown = true);
        Assert.Contains("firstRunCompleted", File.ReadAllText(paths.SettingsFile));
        service.Update(s => s.StartWithWindows = true);
        Assert.True(File.Exists(paths.SettingsFile + ".bak"));
    }
}
