using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Engine.Import;

/// <summary>Finding and reading her OBS scenes, always read-only, in made-up OBS settings folders.</summary>
public sealed class ObsImportLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));

    public ObsImportLocatorTests() => Directory.CreateDirectory(_root);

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

    // --- Where OBS keeps its settings ----------------------------------------------------------------------------

    [Fact]
    public void TheTestFolderWinsOverEverythingElse()
    {
        var custom = Folder("custom");
        var appData = Folder("appdata");
        Folder(@"appdata\obs-studio");

        var root = ObsImportLocator.FindConfigRoot(new TestObsProcess(Folder("portable")), Env((ObsImportLocator.ConfigDirVariable, custom)), appData);

        Assert.Equal(custom, root);
    }

    [Fact]
    public void AMissingTestFolderFindsNothingRatherThanTheRealOne()
    {
        var appData = Folder("appdata");
        Folder(@"appdata\obs-studio");

        var root = ObsImportLocator.FindConfigRoot(
            new TestObsProcess(Folder("portable")),
            Env((ObsImportLocator.ConfigDirVariable, Path.Combine(_root, "missing"))),
            appData);

        Assert.Null(root);
    }

    [Fact]
    public void UsesTheSettingsOfTheObsStreamStudioUses()
    {
        var portable = Folder("portable");
        var appData = Folder("appdata");
        Folder(@"appdata\obs-studio");

        Assert.Equal(portable, ObsImportLocator.FindConfigRoot(new TestObsProcess(portable), Env(), appData));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FallsBackToTheStandardFolder(bool processFails)
    {
        var appData = Folder("appdata");
        var standard = Folder(@"appdata\obs-studio");
        IObsProcess process = processFails ? new FailingObsProcess() : new TestObsProcess(Path.Combine(_root, "gone"));

        Assert.Equal(standard, ObsImportLocator.FindConfigRoot(process, Env(), appData));
    }

    [Fact]
    public void ATestCopyOfStreamStudioNeverReadsTheRealFolder()
    {
        var appData = Folder("appdata");
        Folder(@"appdata\obs-studio");

        Assert.Null(ObsImportLocator.FindConfigRoot(null, Env((AppPaths.DataRootVariable, Folder("data"))), appData));
        Assert.Null(ObsImportLocator.FindConfigRoot(new TestObsProcess(null), Env((AppPaths.DataRootVariable, Folder("data"))), appData));
    }

    [Fact]
    public void WithoutAnAppDataFolderThereIsNothingToFind()
    {
        Assert.Null(ObsImportLocator.FindConfigRoot(null, Env(), ""));
    }

    [Fact]
    public void WithoutObsInstalledThereIsNothingToFind()
    {
        Assert.Null(ObsImportLocator.FindConfigRoot(null, Env(), Folder("appdata")));
    }

    // --- Which collection ----------------------------------------------------------------------------------------

    [Fact]
    public void ReadsTheCollectionObsOpensNamedAsInObs()
    {
        Write("global.ini", "[Basic]\nSceneCollection=Old\nSceneCollectionFile=Old\n");
        Write("user.ini", "[Basic]\nSceneCollection=My Scenes\nSceneCollectionFile=My_Scenes\n");
        Write(@"basic\scenes\Old.json", Collection("Old scene"), DateTime.UtcNow);
        Write(@"basic\scenes\My_Scenes.json", Collection("Just Chatting"), DateTime.UtcNow.AddDays(-1));

        var files = Read();

        Assert.Equal(_root, files.ConfigRoot);
        Assert.Equal(ScenesPath("My_Scenes.json"), files.CollectionPath);
        Assert.Equal("My Scenes", files.CollectionName);
        Assert.Equal("Just Chatting", FirstSceneName(files));
    }

    [Fact]
    public void OlderObsKeepsItInGlobalIni()
    {
        Write("global.ini", "[Basic]\nSceneCollection=Untitled\nSceneCollectionFile=Untitled\n");
        Write(@"basic\scenes\Untitled.json", Collection("Just Chatting"), DateTime.UtcNow.AddDays(-1));
        Write(@"basic\scenes\Newer.json", Collection("Newer"), DateTime.UtcNow);

        var files = Read();

        Assert.Equal(ScenesPath("Untitled.json"), files.CollectionPath);
        Assert.Equal("Untitled", files.CollectionName);
    }

    [Fact]
    public void UsesObsOwnBackupWhenTheCollectionIsDamaged()
    {
        Write("global.ini", "[Basic]\nSceneCollection=Untitled\nSceneCollectionFile=Untitled\n");
        Write(@"basic\scenes\Untitled.json", "{ \"sources\": [ broken", DateTime.UtcNow.AddDays(-2));
        Write(@"basic\scenes\Untitled.json.bak", Collection("From the backup"), DateTime.UtcNow.AddDays(-3));
        Write(@"basic\scenes\Other.json", Collection("Other"), DateTime.UtcNow);

        var files = Read();

        Assert.Equal(ScenesPath("Untitled.json.bak"), files.CollectionPath);
        Assert.Equal("Untitled", files.CollectionName);
        Assert.Equal("From the backup", FirstSceneName(files));
    }

    [Fact]
    public void FallsBackToTheNewestCollectionNamedAfterItsFile()
    {
        Write("global.ini", "[Basic]\nSceneCollection=Gone\nSceneCollectionFile=Gone\n");
        Write(@"basic\scenes\Older.json", Collection("Older"), DateTime.UtcNow.AddDays(-2));
        Write(@"basic\scenes\Newer.json", Collection("Newer"), DateTime.UtcNow.AddDays(-1));
        Write(@"basic\scenes\NotScenes.json", "{ \"name\": \"Not scenes\" }", DateTime.UtcNow);
        Write(@"basic\scenes\Older.json.bak", Collection("A backup"), DateTime.UtcNow.AddHours(1));

        var files = Read();

        Assert.Equal(ScenesPath("Newer.json"), files.CollectionPath);
        Assert.Equal("Newer", files.CollectionName);
    }

    [Theory]
    [InlineData(@"..\..\Secrets")]
    [InlineData("C:Other")]
    [InlineData("a/b")]
    public void IgnoresACollectionFileThatIsntJustAName(string file)
    {
        Write("global.ini", $"[Basic]\nSceneCollection=Sneaky\nSceneCollectionFile={file}\n");
        Write(@"basic\scenes\Mine.json", Collection("Mine"));

        var files = Read();

        Assert.Null(ObsImportLocator.ActiveCollectionFile(_root));
        Assert.Equal(ScenesPath("Mine.json"), files.CollectionPath);
        Assert.Equal("Mine", files.CollectionName);
    }

    [Fact]
    public void TheNameInsideTheCollectionComesFirst()
    {
        Write("global.ini", "[Basic]\nSceneCollection=From the INI\nSceneCollectionFile=Untitled\n");
        Write(@"basic\scenes\Untitled.json", Collection("Scene", name: "  From the file  "));

        Assert.Equal("From the file", Read().CollectionName);
    }

    [Fact]
    public void NothingToReadWithoutScenes()
    {
        Write("global.ini", "[Basic]\nSceneCollectionFile=Untitled\n");
        Assert.Null(ObsImportLocator.Read(_root));

        Write(@"basic\scenes\Untitled.json", "not json");
        Write(@"basic\scenes\Empty.json", string.Empty);
        Write(@"basic\scenes\List.json", "[1, 2]");
        Assert.Null(ObsImportLocator.Read(_root));
    }

    [Fact]
    public void A_collection_locked_for_a_moment_is_still_read()
    {
        Write("global.ini", "[Basic]\nSceneCollectionFile=Untitled\n");
        Write(@"basic\scenes\Untitled.json", Collection("Scene"));
        var locked = new FileStream(ScenesPath("Untitled.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // Its own thread, so a busy thread pool can't hold the file past the reader's last try.
        var release = new Thread(() =>
        {
            Thread.Sleep(30);
            locked.Dispose();
        });
        release.Start();

        var files = ObsImportLocator.Read(_root, ScenesPath("Untitled.json"));
        release.Join();

        Assert.Equal("Scene", FirstSceneName(files!));
    }

    [Fact]
    public void A_collection_that_cant_be_read_is_tried_four_times_with_a_pause_after_each()
    {
        Write(@"basic\scenes\Untitled.json", "not json");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Null(ObsImportLocator.Read(_root, ScenesPath("Untitled.json")));

        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(180), $"It gave up after {clock.Elapsed.TotalMilliseconds} ms.");
    }

    // --- The profile (picture and quality) -----------------------------------------------------------------------

    [Fact]
    public void ReadsTheActiveProfile()
    {
        WriteProfileSetup();

        var files = Read();

        Assert.Equal("1280", files.BasicIni?.Get("Video", "OutputCX"));
        Assert.Equal(4000, files.StreamEncoder?["bitrate"]?.GetValue<int>());
    }

    [Fact]
    public void WithoutAProfileThereAreNoQualitySettings()
    {
        Write("global.ini", "[Basic]\nProfileDir=Missing\nSceneCollectionFile=Untitled\n");
        Write(@"basic\scenes\Untitled.json", Collection("Scene"));

        var files = Read();

        Assert.Null(files.BasicIni);
        Assert.Null(files.StreamEncoder);
    }

    [Fact]
    public void ADamagedEncoderFileStillReadsTheProfile()
    {
        WriteProfileSetup();
        Write(@"basic\profiles\Streaming\streamEncoder.json", "{ bitrate");

        var files = Read();

        Assert.NotNull(files.BasicIni);
        Assert.Null(files.StreamEncoder);
    }

    // --- Read-only ---------------------------------------------------------------------------------------------

    [Fact]
    public void ReadingChangesNothingAndWorksWhileObsHasTheFilesOpen()
    {
        WriteProfileSetup();
        Write(@"basic\scenes\Untitled.json.bak", Collection("Backup"));
        var before = Snapshot();

        using (Hold(@"basic\scenes\Untitled.json"))
        using (Hold("global.ini"))
        using (Hold(@"basic\profiles\Streaming\basic.ini"))
        using (Hold(@"basic\profiles\Streaming\streamEncoder.json"))
        {
            var files = Read();

            Assert.Equal("Untitled", files.CollectionName);
            Assert.NotNull(files.BasicIni);
            Assert.NotNull(files.StreamEncoder);
        }

        Assert.Equal(before, Snapshot());
    }

    // --- Helpers -----------------------------------------------------------------------------------------------

    private ObsImportFiles Read() => ObsImportLocator.Read(_root) ?? throw new InvalidOperationException("Nothing was read.");

    private void WriteProfileSetup()
    {
        Write("global.ini", "[General]\nLanguage=en-US\n\n[Basic]\nProfile=Streaming\nProfileDir=Streaming\nSceneCollection=Untitled\nSceneCollectionFile=Untitled\n");
        Write(@"basic\profiles\Streaming\basic.ini", "[General]\nName=Streaming\n\n[Video]\nBaseCX=1920\nBaseCY=1080\nOutputCX=1280\nOutputCY=720\n");
        Write(@"basic\profiles\Streaming\streamEncoder.json", "{ \"bitrate\": 4000 }");
        Write(@"basic\scenes\Untitled.json", Collection("Just Chatting"));
    }

    private static string Collection(string scene, string? name = null)
    {
        var collection = new JsonObject
        {
            ["current_scene"] = scene,
            ["sources"] = new JsonArray(new JsonObject { ["id"] = "scene", ["versioned_id"] = "scene", ["name"] = scene, ["settings"] = new JsonObject { ["items"] = new JsonArray() } }),
        };
        if (name is not null)
        {
            collection["name"] = name;
        }

        return collection.ToJsonString();
    }

    private static string? FirstSceneName(ObsImportFiles files) => files.Collection["sources"]?[0]?["name"]?.GetValue<string>();

    private string ScenesPath(string file) => Path.Combine(_root, "basic", "scenes", file);

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    private void Write(string relative, string text, DateTime? modifiedUtc = null)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.Replace("\n", "\r\n", StringComparison.Ordinal));
        if (modifiedUtc is { } at)
        {
            File.SetLastWriteTimeUtc(path, at);
        }
    }

    /// <summary>Holds a file open for writing, as OBS does while it saves.</summary>
    private FileStream Hold(string relative) =>
        new(Path.Combine(_root, relative), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

    /// <summary>Every folder and file with its size, time and contents' hash.</summary>
    private string Snapshot()
    {
        var entries = Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => File.Exists(path)
                ? string.Create(CultureInfo.InvariantCulture, $"{Path.GetRelativePath(_root, path)}|{new FileInfo(path).Length}|{File.GetLastWriteTimeUtc(path):O}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}")
                : Path.GetRelativePath(_root, path) + @"\");
        return string.Join(Environment.NewLine, entries);
    }

    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    /// <summary>An OBS whose settings folder can't be looked up.</summary>
    private sealed class FailingObsProcess : IObsProcess
    {
        public ObsProcessStatus Status => ObsProcessStatus.Unknown;

        public event EventHandler? StatusChanged { add { } remove { } }

        public ObsProcessStatus Refresh() => Status;

        public string? FindConfigFolder() => throw new UnauthorizedAccessException("Access denied.");

        public Task<ObsActionResult> StartAsync(bool minimized = true, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ObsActionResult> ShowAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ObsActionResult> RestartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> WhyNotSafeToCloseAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ObsActionResult> RunWithObsClosedAsync(Func<CancellationToken, Task<string>> work, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
