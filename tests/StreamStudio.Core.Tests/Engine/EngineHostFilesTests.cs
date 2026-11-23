using System.Runtime.InteropServices;
using StreamStudio.Core.Engine;

namespace StreamStudio.Core.Tests.Engine;

public sealed class EngineHostFilesTests : IDisposable
{
    private static readonly DateTime OldTime = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly string[] EngineFiles =
    [
        "StreamStudio.Engine.exe",
        "StreamStudio.Engine.dll",
        "StreamStudio.Engine.Contracts.dll",
        "StreamStudio.Engine.runtimeconfig.json",
    ];

    // Not named after the engine, but a build that isn't one single file can't run without them.
    private static readonly string[] Libraries =
    [
        "Microsoft.ML.OnnxRuntime.dll",
        "System.Numerics.Tensors.dll",
        "System.Security.Cryptography.ProtectedData.dll",
        "onnxruntime.dll",
        "onnxruntime_providers_shared.dll",
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-engine-tests", "hostfiles-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly string _runtime;
    private readonly string _bin;

    public EngineHostFilesTests()
    {
        _source = Path.Combine(_root, "app", "engine");
        _runtime = Path.Combine(_root, "tools", "obs", "32.2.2");
        _bin = Path.Combine(_runtime, "bin", "64bit");
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(_bin);

        WriteSource("StreamStudio.Engine.exe", "engine exe");
        WriteSource("StreamStudio.Engine.dll", "engine dll");
        WriteSource("StreamStudio.Engine.Contracts.dll", "contracts dll");
        WriteSource("StreamStudio.Engine.runtimeconfig.json", "{}");
        WriteSource("Microsoft.Extensions.Logging.dll", "not ours to copy");
        WriteSource("StreamStudio.Engine.dll.old-12345678", "an old copy");
        WriteSource("StreamStudio.Engine.x.tmp", "half written");
        File.WriteAllText(Path.Combine(_bin, "obs.dll"), "libobs");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void MissingObsRuntimeAsksForTheDownload()
    {
        File.Delete(Path.Combine(_bin, "obs.dll"));

        var ex = Assert.Throws<EngineUnavailableException>(() => Files().Prepare(_runtime));

        Assert.True(ex.Permanent);
        Assert.Equal("The video engine's files are missing. Open Setup and download the video engine again.", ex.Message);
    }

    [Fact]
    public void MissingEngineProgramAsksForAReinstall()
    {
        File.Delete(Path.Combine(_source, "StreamStudio.Engine.exe"));

        var ex = Assert.Throws<EngineUnavailableException>(() => Files().Prepare(_runtime));

        Assert.True(ex.Permanent);
        Assert.Equal("Part of Stream Studio is missing (StreamStudio.Engine.exe). Reinstall Stream Studio to fix it.", ex.Message);
    }

    [Fact]
    public void CopiesOnlyTheEnginesOwnFilesNextToObs()
    {
        var target = Files().Prepare(_runtime);

        Assert.Equal(Path.Combine(_bin, "StreamStudio.Engine.exe"), target.ExecutablePath);
        Assert.Equal(_bin, target.WorkingDirectory);
        string[] expected = ["obs.dll", EngineHostFiles.ManifestName, .. EngineFiles];
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            Directory.GetFiles(_bin).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var name in EngineFiles)
        {
            Assert.Equal(File.ReadAllText(Path.Combine(_source, name)), File.ReadAllText(Path.Combine(_bin, name)));
            Assert.Equal(OldTime, File.GetLastWriteTimeUtc(Path.Combine(_bin, name)));
        }

        Assert.Equal(
            ["StreamStudio.Engine.Contracts.dll", "StreamStudio.Engine.dll", "StreamStudio.Engine.exe", "StreamStudio.Engine.runtimeconfig.json"],
            File.ReadAllLines(Path.Combine(_bin, EngineHostFiles.ManifestName)));
        Assert.Equal("libobs", File.ReadAllText(Path.Combine(_bin, "obs.dll")));
    }

    [Fact]
    public void LeavesUnchangedFilesAlone()
    {
        var files = Files();
        files.Prepare(_runtime);
        var exe = Path.Combine(_bin, "StreamStudio.Engine.exe");
        var manifest = Path.Combine(_bin, EngineHostFiles.ManifestName);

        // Same size and time as the source: it counts as the same file, so a copy would show as the source's text.
        File.WriteAllText(exe, "ENGINE EXE");
        File.SetLastWriteTimeUtc(exe, OldTime);
        var manifestTime = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(manifest, manifestTime);

        files.Prepare(_runtime);

        Assert.Equal("ENGINE EXE", File.ReadAllText(exe));
        Assert.Equal(manifestTime, File.GetLastWriteTimeUtc(manifest));
    }

    [Fact]
    public void ReplacesFilesThatChanged()
    {
        var files = Files();
        files.Prepare(_runtime);
        var newer = OldTime.AddHours(1);
        WriteSource("StreamStudio.Engine.dll", "engine dll v2", newer);
        File.WriteAllText(Path.Combine(_bin, "StreamStudio.Engine.Contracts.dll"), "x");

        files.Prepare(_runtime);

        Assert.Equal("engine dll v2", File.ReadAllText(Path.Combine(_bin, "StreamStudio.Engine.dll")));
        Assert.Equal(newer, File.GetLastWriteTimeUtc(Path.Combine(_bin, "StreamStudio.Engine.dll")));
        Assert.Equal("contracts dll", File.ReadAllText(Path.Combine(_bin, "StreamStudio.Engine.Contracts.dll")));
        Assert.Equal(OldTime, File.GetLastWriteTimeUtc(Path.Combine(_bin, "StreamStudio.Engine.Contracts.dll")));
        AssertNoLeftovers();
    }

    [Fact]
    public void RemovesFilesAnOlderVersionCopiedButNeverOthers()
    {
        File.WriteAllText(Path.Combine(_bin, "StreamStudio.Engine.Old.dll"), "from an older Stream Studio");
        File.WriteAllText(Path.Combine(_bin, "obs-frontend-api.dll"), "OBS's");
        File.WriteAllText(Path.Combine(_runtime, "StreamStudio.Engine.Evil.dll"), "outside the folder");
        File.WriteAllLines(
            Path.Combine(_bin, EngineHostFiles.ManifestName),
            ["StreamStudio.Engine.Old.dll", "obs-frontend-api.dll", "obs.dll", @"..\..\StreamStudio.Engine.Evil.dll", "", "StreamStudio.Engine.exe"]);

        Files().Prepare(_runtime);

        Assert.False(File.Exists(Path.Combine(_bin, "StreamStudio.Engine.Old.dll")));
        Assert.True(File.Exists(Path.Combine(_bin, "obs-frontend-api.dll")));
        Assert.True(File.Exists(Path.Combine(_bin, "obs.dll")));
        Assert.True(File.Exists(Path.Combine(_runtime, "StreamStudio.Engine.Evil.dll")));
        Assert.Equal(
            ["StreamStudio.Engine.Contracts.dll", "StreamStudio.Engine.dll", "StreamStudio.Engine.exe", "StreamStudio.Engine.runtimeconfig.json"],
            File.ReadAllLines(Path.Combine(_bin, EngineHostFiles.ManifestName)));
    }

    [Fact]
    public void CleansUpItsOwnLeftoversOnly()
    {
        File.WriteAllText(Path.Combine(_bin, "StreamStudio.Engine.exe.old-abcdef12"), "renamed while running");
        File.WriteAllText(Path.Combine(_bin, "StreamStudio.Engine.dll.1234abcd.tmp"), "half copied");
        File.WriteAllText(Path.Combine(_bin, "obs.dll.old-12345678"), "OBS's");

        Files().Prepare(_runtime);

        AssertNoLeftovers();
        Assert.True(File.Exists(Path.Combine(_bin, "obs.dll.old-12345678")));
    }

    [Fact]
    public void CopiesTheLibrariesATestBuildOfTheEngineKeepsBesideIt()
    {
        foreach (var name in Libraries)
        {
            WriteSource(name, "the " + name);
        }

        var files = Files();
        files.Prepare(_runtime);

        foreach (var name in Libraries)
        {
            Assert.Equal("the " + name, File.ReadAllText(Path.Combine(_bin, name)));
        }

        var manifest = Path.Combine(_bin, EngineHostFiles.ManifestName);
        string[] expected = [.. EngineFiles, .. Libraries];
        Assert.Equal(expected.Order(StringComparer.OrdinalIgnoreCase), File.ReadAllLines(manifest));

        // Nothing changed, so the list isn't written out again.
        var manifestTime = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(manifest, manifestTime);
        files.Prepare(_runtime);
        Assert.Equal(manifestTime, File.GetLastWriteTimeUtc(manifest));
    }

    [Fact]
    public void RemovesTheLibrariesAnOlderBuildCopiedOnceTheEngineHasThemInsideItButNeverLookAlikes()
    {
        File.WriteAllText(Path.Combine(_bin, "onnxruntime.dll"), "from a test build");
        File.WriteAllText(Path.Combine(_bin, "onnxruntime_gpu.dll"), "not one of ours");
        File.WriteAllLines(
            Path.Combine(_bin, EngineHostFiles.ManifestName),
            ["onnxruntime.dll", "onnxruntime_gpu.dll", "StreamStudio.Engine.exe"]);

        Files().Prepare(_runtime);

        Assert.False(File.Exists(Path.Combine(_bin, "onnxruntime.dll")));
        Assert.True(File.Exists(Path.Combine(_bin, "onnxruntime_gpu.dll")));
    }

    [Fact]
    public void CleansUpTheLeftoversOfTheLibrariesToo()
    {
        File.WriteAllText(Path.Combine(_bin, "onnxruntime.dll.old-abcdef12"), "renamed while running");
        File.WriteAllText(Path.Combine(_bin, "Microsoft.ML.OnnxRuntime.dll.1234abcd.tmp"), "half copied");
        File.WriteAllText(Path.Combine(_bin, "onnxruntime_gpu.dll.old-12345678"), "not one of ours");

        Files().Prepare(_runtime);

        Assert.Empty(Directory.GetFiles(_bin, "onnxruntime.dll.*"));
        Assert.Empty(Directory.GetFiles(_bin, "Microsoft.ML.OnnxRuntime.dll.*"));
        Assert.True(File.Exists(Path.Combine(_bin, "onnxruntime_gpu.dll.old-12345678")));
    }

    [Fact]
    public void ACopyThatFailsSaysRestartingHelps()
    {
        Directory.CreateDirectory(Path.Combine(_bin, "StreamStudio.Engine.exe"));

        var ex = Assert.Throws<EngineUnavailableException>(() => Files().Prepare(_runtime));

        Assert.False(ex.Permanent);
        Assert.Equal("Stream Studio couldn't set up the video engine's files. Restarting Stream Studio usually fixes this.", ex.Message);
        Assert.True(ex.InnerException is IOException or UnauthorizedAccessException, $"Unexpected inner exception: {ex.InnerException}");
        AssertNoLeftovers();
    }

    [Fact]
    public async Task ReplacesAFileThatsInUseByMovingItAside()
    {
        var systemDll = Path.Combine(Environment.SystemDirectory, "version.dll");
        Assert.SkipUnless(File.Exists(systemDll), "Needs a small Windows DLL to load.");
        const string Name = "StreamStudio.Engine.Native.dll";
        File.Copy(systemDll, Path.Combine(_source, Name));
        File.SetLastWriteTimeUtc(Path.Combine(_source, Name), OldTime);
        var files = Files();
        files.Prepare(_runtime);

        var loaded = Path.Combine(_bin, Name);
        var handle = NativeLibrary.Load(loaded);
        try
        {
            var newer = OldTime.AddHours(1);
            File.SetLastWriteTimeUtc(Path.Combine(_source, Name), newer);

            files.Prepare(_runtime);

            Assert.Equal(newer, File.GetLastWriteTimeUtc(loaded));
            Assert.Single(Directory.GetFiles(_bin, Name + ".old-*"));
        }
        finally
        {
            NativeLibrary.Free(handle);
        }

        await EngineTestHarness.EventuallyAsync(
            () =>
            {
                files.Prepare(_runtime);
                return Directory.GetFiles(_bin, "*.old-*").Length == 0;
            },
            "the moved-aside copy to be removed once nothing uses it");
    }

    [Fact]
    public void TheAppsCopyIsInItsEngineFolder()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "engine"), EngineHostFiles.ForApp().SourceDirectory);
    }

    private EngineHostFiles Files() => new(_source);

    private void WriteSource(string name, string content, DateTime? time = null)
    {
        var path = Path.Combine(_source, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, time ?? OldTime);
    }

    private void AssertNoLeftovers()
    {
        var leftovers = Directory.GetFiles(_bin)
            .Select(Path.GetFileName)
            .Where(n => n!.StartsWith("StreamStudio.Engine", StringComparison.OrdinalIgnoreCase)
                && (n.Contains(".old-", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        Assert.Empty(leftovers);
    }
}
