using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Reimport;
using StreamStudio.Core.Engine.Import.Streamlabs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Tests.Engine.Import.Reimport;

public sealed class SceneImportBringOverServiceTests : IAsyncDisposable
{
    private readonly EngineTestHarness _harness = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 10, 12, 34, 0, TimeSpan.Zero));

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task AppliesWithBackupAndUndoRestoresPreviousScenesAndLedger()
    {
        var current = Collection([Scene("Just Chatting")]);
        var incoming = Collection([Scene("Just Chatting"), Scene("Gaming")]);
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        File.WriteAllText(_harness.Paths.EngineScenesFile, current.ToJsonString());
        await _harness.StartAsync();
        var service = Service();
        var plan = SceneImportComparer.Compare(new SceneImportCompareInput(Origin(), current, incoming, new ImportLedger(), _time.GetUtcNow()));

        var result = await service.ApplyAsync(new SceneImportApplyRequest(plan, plan.Changes.ToDictionary(c => c.Id, c => c.DefaultChoice)), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.CanUndo);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Contains("Gaming", File.ReadAllText(_harness.Paths.EngineScenesFile), StringComparison.Ordinal);
        var ledgerPath = Path.Combine(_harness.Paths.EngineDir, SceneImportBringOverService.LedgerFileName);
        Assert.True(File.Exists(ledgerPath));
        var ledger = JsonSerializer.Deserialize<ImportLedger>(File.ReadAllText(ledgerPath));
        Assert.NotNull(ledger);
        var saved = JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineScenesFile))!.AsObject();
        Assert.Empty(SceneImportComparer.Compare(new SceneImportCompareInput(Origin(), saved, incoming, ledger, _time.GetUtcNow())).Changes);

        var undo = await service.UndoLastAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(undo.CanUndo);
        Assert.Equal(current.ToJsonString(), JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineScenesFile))!.ToJsonString());
    }

    [Fact]
    public async Task RefusesWhileLiveAndChangesNothing()
    {
        var current = Collection([Scene("Just Chatting")]);
        var incoming = Collection([Scene("Just Chatting"), Scene("Gaming")]);
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        File.WriteAllText(_harness.Paths.EngineScenesFile, current.ToJsonString());
        _harness.Relay.Status = RelayStatus.Initial with { Phase = RelayPhase.Live };
        await _harness.StartAsync();
        var plan = SceneImportComparer.Compare(new SceneImportCompareInput(Origin(), current, incoming, new ImportLedger(), _time.GetUtcNow()));

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ApplyAsync(new SceneImportApplyRequest(plan, new Dictionary<string, SceneImportChoiceKind>()), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("live", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(current.ToJsonString(), JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineScenesFile))!.ToJsonString());
    }

    [Theory]
    [InlineData(true, 2560, 1440)]
    [InlineData(false, 1920, 1080)]
    public async Task StreamlabsLayoutsAreSizedForThePictureTheEngineDraws(bool engineHasAPicture, int width, int height)
    {
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        if (engineHasAPicture)
        {
            File.WriteAllText(_harness.Paths.EngineSettingsFile, """{ "version": 1, "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 } }""");
        }

        var streamlabs = new FakeStreamlabs(2560, 1440);

        var plan = await Service(streamlabs).PreviewStreamlabsAsync("fake-collection", TestContext.Current.CancellationToken);

        Assert.Equal([(width, height)], streamlabs.AskedFor);
        var resized = plan.Notes.Select(n => n.Text).Where(t => t.Contains("resized", StringComparison.Ordinal)).ToList();
        if (engineHasAPicture)
        {
            Assert.Empty(resized);
        }
        else
        {
            Assert.Equal(["Your Streamlabs layouts were made for a 2560×1440 picture, so they're resized to fit Stream Studio's 1920×1080 picture."], resized);
        }
    }

    // She'll likely copy her Streamlabs scenes with 0.4.0, which left out the phone layout, before 0.5.0 arrives.
    [Fact]
    public async Task ScenesCopiedFromStreamlabsBeforeTikTokLayoutsCameOverTakeThemWithoutCopyingAnythingTwice()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        await _harness.StartAsync();
        var withPhoneLayout = SceneImportComparerTests.PhoneLayoutCollection();
        var streamlabs = new FakeStreamlabs(1920, 1080) { Collection = SceneImportComparerTests.WithoutTikTok((JsonObject)withPhoneLayout.DeepClone()) };
        var service = Service(streamlabs);
        var first = await service.PreviewStreamlabsAsync("fake-collection", cancellationToken);
        await service.ApplyAsync(new SceneImportApplyRequest(first, Defaults(first)), cancellationToken: cancellationToken);
        ForgetTikTokLayoutsLike040();
        var copied = SavedScenes();
        Assert.Equal(["Alert box", "Game Capture", "Gameplay", "Just Chatting", "Logo", "Webcam"], Names(copied));
        Assert.Empty(SceneImportComparerTests.TikTokLayouts(copied));

        streamlabs.Collection = withPhoneLayout;
        var plan = await service.PreviewStreamlabsAsync("fake-collection", cancellationToken);

        Assert.Equal(["tiktok:Gameplay", "tiktok:Just Chatting"], plan.Changes.Select(c => c.Id).ToArray());
        Assert.All(plan.Changes, change =>
        {
            Assert.Equal(SceneImportChangeKind.TikTokLayout, change.Kind);
            Assert.False(change.IsConflict);
            Assert.Equal(SceneImportChoiceKind.UseTheirs, change.DefaultChoice);
        });

        await service.ApplyAsync(new SceneImportApplyRequest(plan, Defaults(plan)), cancellationToken: cancellationToken);

        var saved = SavedScenes();
        Assert.Equal(Names(copied), Names(saved));
        Assert.Equal(copied.ToJsonString(), SceneImportComparerTests.WithoutTikTok((JsonObject)saved.DeepClone()).ToJsonString());
        Assert.Equal(SceneImportComparerTests.TikTokLayouts(withPhoneLayout), SceneImportComparerTests.TikTokLayouts(saved));
        Assert.Empty((await service.PreviewStreamlabsAsync("fake-collection", cancellationToken)).Changes);
    }

    // Her real path, through the real converter: 0.4.0 copies her scenes, then 0.5.0 adds the TikTok layout to them.
    [Fact]
    public async Task TheChatBoxStaysOffTikTokWhenItsLayoutComesOntoScenes040Copied()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        await _harness.StartAsync();
        var slobs = Path.Combine(_harness.Root, "slobs-client");
        StreamlabsScenesTests.WriteChatBoxCollection(slobs);
        var streamlabs = new CopiedBy040(new StreamlabsScenes(null, new StreamlabsScenesOptions
        {
            Environment = key => key == "STREAMSTUDIO_SLOBS_CONFIG_DIR" ? slobs : null,
            AppDataFolder = Path.Combine(_harness.Root, "no-real-appdata"),
            Sleep = _ => { },
        }));
        var service = Service(streamlabs);
        var first = await service.PreviewStreamlabsAsync("main", cancellationToken);
        await service.ApplyAsync(new SceneImportApplyRequest(first, Defaults(first)), cancellationToken: cancellationToken);
        ForgetTikTokLayoutsLike040();
        var copied = SavedScenes();
        Assert.Empty(SceneImportComparerTests.TikTokLayouts(copied));

        streamlabs.Has050 = true;
        var plan = await service.PreviewStreamlabsAsync("main", cancellationToken);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("tiktok:Gameplay", change.Id);
        Assert.Equal(SceneImportChoiceKind.UseTheirs, change.DefaultChoice);
        Assert.Equal("Places 3 things where your vertical (phone) layout has them, and hides 1 on TikTok.", change.Preview);
        Assert.Single(plan.Notes, n => n.Text == StreamlabsScenesTests.ChatBoxNote);

        await service.ApplyAsync(new SceneImportApplyRequest(plan, Defaults(plan)), cancellationToken: cancellationToken);

        var saved = SavedScenes();
        Assert.Equal(Names(copied), Names(saved));
        Assert.Equal(copied.ToJsonString(), SceneImportComparerTests.WithoutTikTok((JsonObject)saved.DeepClone()).ToJsonString());
        Assert.True((bool)SceneImportComparerTests.ItemNamed(saved, "Gameplay", "Twitch chat")["visible"]!);
        Assert.False((bool)SceneImportComparerTests.TikTokOf(saved, "Gameplay", "Twitch chat")!["shown"]!);
        Assert.All(new[] { "Alert box", "Chatbox", "Chat highlight" }, name => Assert.Null(SceneImportComparerTests.TikTokOf(saved, "Gameplay", name)!["shown"]));
        Assert.Empty((await service.PreviewStreamlabsAsync("main", cancellationToken)).Changes);
    }

    // The ledger 0.4.0 wrote knows nothing about TikTok layouts.
    private void ForgetTikTokLayoutsLike040()
    {
        var ledgerPath = Path.Combine(_harness.Paths.EngineDir, SceneImportBringOverService.LedgerFileName);
        var ledger = JsonNode.Parse(File.ReadAllText(ledgerPath))!.AsObject();
        foreach (var (_, origin) in ledger["Origins"]!.AsObject())
        {
            origin!.AsObject().Remove("TikTok");
        }

        File.WriteAllText(ledgerPath, ledger.ToJsonString());
    }

    private SceneImportBringOverService Service(IStreamlabsScenes? streamlabs = null) => new(
        _harness.Settings,
        _harness.Tools,
        _harness.Relay,
        _harness.Supervisor,
        new TestOverlay(),
        null,
        streamlabs,
        _harness.Paths,
        _time,
        NullLogger<SceneImportBringOverService>.Instance,
        new ObsImportOptions { StartTimeout = TimeSpan.FromSeconds(5), RequestTimeout = TimeSpan.FromSeconds(1) });

    private static SceneImportOrigin Origin() => new(SceneImportOriginKind.Obs, @"C:\FakeObs\basic\scenes\Untitled.json", "Untitled");

    private static Dictionary<string, SceneImportChoiceKind> Defaults(SceneImportPlan plan) => plan.Changes.ToDictionary(c => c.Id, c => c.DefaultChoice);

    private JsonObject SavedScenes() => WebAddressSecrets.RevealCollection(JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineScenesFile))!.AsObject());

    private static List<string> Names(JsonObject collection) =>
        [.. ((JsonArray)collection["sources"]!).OfType<JsonObject>().Select(s => (string?)s["name"] ?? string.Empty).Order(StringComparer.Ordinal)];

    private static JsonObject Collection(IEnumerable<JsonObject> sources) => new()
    {
        ["name"] = "Test",
        ["sources"] = new JsonArray([.. sources]),
    };

    private static JsonObject Scene(string name) => new()
    {
        ["name"] = name,
        ["id"] = "scene",
        ["settings"] = new JsonObject { ["items"] = new JsonArray() },
    };

    private sealed class FakeStreamlabs(int sourceWidth, int sourceHeight) : IStreamlabsScenes
    {
        public List<(int Width, int Height)> AskedFor { get; } = [];

        // What the converter hands over; each conversion gets its own copy.
        public JsonObject Collection { get; set; } = SceneImportBringOverServiceTests.Collection([Scene("Just Chatting")]);

        public IReadOnlyList<StreamlabsCollectionInfo> ListCollections() => [new("fake-collection", "Main", null, true)];

        public StreamlabsCollectionInfo? DefaultCollection() => ListCollections()[0];

        public StreamlabsConversion? Convert(string collectionId, int canvasWidth, int canvasHeight)
        {
            AskedFor.Add((canvasWidth, canvasHeight));
            return new StreamlabsConversion((JsonObject)Collection.DeepClone(), "Main", sourceWidth, sourceHeight, []);
        }
    }

    // The real converter, but until Has050 is set it hands over what 0.4.0 did: the same scenes, no TikTok layouts.
    private sealed class CopiedBy040(IStreamlabsScenes converter) : IStreamlabsScenes
    {
        public bool Has050 { get; set; }

        public IReadOnlyList<StreamlabsCollectionInfo> ListCollections() => converter.ListCollections();

        public StreamlabsCollectionInfo? DefaultCollection() => converter.DefaultCollection();

        public StreamlabsConversion? Convert(string collectionId, int canvasWidth, int canvasHeight)
        {
            var conversion = converter.Convert(collectionId, canvasWidth, canvasHeight);
            return conversion is null || Has050
                ? conversion
                : conversion with { ObsCollection = SceneImportComparerTests.WithoutTikTok(conversion.ObsCollection), Notes = [] };
        }
    }
}
