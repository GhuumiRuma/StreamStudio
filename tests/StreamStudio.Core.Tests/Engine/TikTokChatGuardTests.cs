using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>Keeping Twitch chat off TikTok's own picture: what the video engine is told, and what it says is in her scenes.</summary>
public sealed class TikTokChatGuardTests
{
    [Fact]
    public void TheEngineIsToldWhereTheChatBoxIs()
    {
        var chat = new ChatOverlaySettings { Enabled = true, Channel = "example_channel" };

        Assert.Equal(
            """{"overlayPort":17645,"overlayChat":{"x":1440,"y":120,"width":440,"height":640,"rotation":0}}""",
            TikTokChatGuard.Request(17645, chat).ToJsonString());

        // A hidden chat box can show again at any moment, so its place stays off TikTok's picture.
        chat.Visible = false;
        Assert.NotNull(TikTokChatGuard.Request(17645, chat)["overlayChat"]);
    }

    [Fact]
    public void NothingIsKeptOffWhenChatIsOffOrSheShowsItOnTikTok()
    {
        Assert.Equal("""{"overlayPort":17645,"overlayChat":null}""", TikTokChatGuard.Request(17645, new ChatOverlaySettings()).ToJsonString());

        var shown = new ChatOverlaySettings { Enabled = true, ShowOnTikTok = true };
        Assert.Null(TikTokChatGuard.Request(17645, shown)["overlayChat"]);
    }

    [Theory]
    [InlineData(450, 90)]
    [InlineData(-270, 90)]
    [InlineData(270, -90)]
    [InlineData(-45, -45)]
    [InlineData(720, 0)]
    public void TurnsAreSentTheShortWayRound(double rotation, double expected)
    {
        var chat = new ChatOverlaySettings { Enabled = true };
        chat.Box.Rotation = rotation;

        Assert.Equal(expected, Area(TikTokChatGuard.Request(1, chat)).Rotation, 9);
    }

    [Fact]
    public void ABoxWithUnreadableNumbersKeepsAllOfTheOverlayOff()
    {
        var whole = (0d, 0d, Stage.Width, Stage.Height, 0d);
        foreach (var change in new Action<LayoutBox>[]
        {
            b => b.X = double.NaN,
            b => b.Y = double.PositiveInfinity,
            b => b.Width = 1_000_000,
            b => b.Height = -200_000,
            b => b.Rotation = double.NegativeInfinity,
        })
        {
            var chat = new ChatOverlaySettings { Enabled = true };
            change(chat.Box);
            Assert.Equal(whole, Area(TikTokChatGuard.Request(1, chat)));
        }

        var missing = new ChatOverlaySettings { Enabled = true, Box = null! };
        Assert.Equal((0d, 0d, 300d, 300d, 0d), Area(TikTokChatGuard.Request(1, missing)));
    }

    [Fact]
    public void TheReportKeepsOnlyChatBoxesItCanRead()
    {
        using var answer = JsonDocument.Parse("""
            {"chatBoxes":[
              5,
              {"sceneName":"Gameplay"},
              {"sceneName":"Gameplay","sourceName":7},
              {"sceneName":"Gameplay","sourceName":"Chat box","visible":"yes","shownOnTikTok":1},
              {"sceneName":"Just Chatting","sourceName":"Big chat","visible":true,"shownOnTikTok":true}
            ]}
            """);

        var report = TikTokChatGuard.ReadReport(answer.RootElement);

        Assert.Equal(
            [new ChatBoxInScene("Gameplay", "Chat box", false, false), new ChatBoxInScene("Just Chatting", "Big chat", true, true)],
            report.ChatBoxes);

        foreach (var odd in new[] { "[]", "{}", """{"chatBoxes":{}}""", "null", "\"chat\"" })
        {
            using var document = JsonDocument.Parse(odd);
            Assert.Empty(TikTokChatGuard.ReadReport(document.RootElement).ChatBoxes);
        }
    }

    [Fact]
    public async Task TheRunningEngineIsToldOnceAndAgainWhenChatChanges()
    {
        var engine = new ChatEngine();
        await using var harness = await StartEngineAsync(engine);
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        using var guard = Create(harness, studio);

        await guard.StartAsync(TestContext.Current.CancellationToken);
        await guard.Settled;
        var first = Assert.Single(engine.Sets);
        Assert.Equal(17645, first["overlayPort"]!.GetValue<int>());
        Assert.Equal(1440, first["overlayChat"]!["x"]!.GetValue<double>());

        // Changes that don't move the chat box aren't sent again.
        studio.Change(StudioAreas.Chat, c => c.FontSize = 40);
        await guard.Settled;
        Assert.Single(engine.Sets);

        studio.Change(StudioAreas.Chat, c => c.Box = new LayoutBox { X = 40, Y = 60, Width = 400, Height = 600 });
        await guard.Settled;
        Assert.Equal(2, engine.Sets.Count);
        Assert.Equal(40, engine.Sets[^1]["overlayChat"]!["x"]!.GetValue<double>());

        studio.Change(StudioAreas.Chat, c => c.ShowOnTikTok = true);
        await guard.Settled;
        Assert.Equal(3, engine.Sets.Count);
        Assert.Null(engine.Sets[^1]["overlayChat"]);

        // Only chat changes matter (or everything changing at once, like a restored backup).
        studio.Change(StudioAreas.Goals, c => c.ShowOnTikTok = false);
        await guard.Settled;
        Assert.Equal(3, engine.Sets.Count);
        studio.Change(StudioAreas.All, _ => { });
        await guard.Settled;
        Assert.Equal(4, engine.Sets.Count);
        Assert.NotNull(engine.Sets[^1]["overlayChat"]);
        Assert.Equal(0, engine.Gets);
    }

    [Fact]
    public async Task ANewEngineIsToldAgainAndReadAgain()
    {
        var engine = new ChatEngine();
        await using var harness = await StartEngineAsync(engine);
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        using var guard = Create(harness, studio);
        await guard.StartAsync(TestContext.Current.CancellationToken);
        guard.Refresh();
        await guard.Settled;
        Assert.Single(engine.Sets);
        Assert.Equal(1, engine.Gets);

        harness.Launcher.Latest!.Crash();
        await harness.WaitForRunningEngineAsync(2);

        await EngineTestHarness.EventuallyAsync(() => engine.Sets.Count == 2 && engine.Gets == 2, "the new engine to be told and read again");
        Assert.True(JsonNode.DeepEquals(engine.Sets[0], engine.Sets[1]));
    }

    [Fact]
    public async Task ReadingHerScenesSaysWhenTheChatBoxesChange()
    {
        var engine = new ChatEngine();
        engine.Answer(new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false));
        await using var harness = await StartEngineAsync(engine);
        using var guard = Create(harness, new FakeStudio());
        var changes = 0;
        guard.Changed += (_, _) => Interlocked.Increment(ref changes);
        Assert.Null(guard.Report);

        guard.Refresh();
        await guard.Settled;
        var box = Assert.Single(guard.Report!.ChatBoxes);
        Assert.Equal(("Gameplay", "Chat box", true, false), (box.SceneName, box.SourceName, box.Visible, box.ShownOnTikTok));
        Assert.Equal(1, Volatile.Read(ref changes));

        guard.Refresh();
        await guard.Settled;
        Assert.Equal(2, engine.Gets);
        Assert.Equal(1, Volatile.Read(ref changes));

        engine.Answer(new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: true));
        guard.Refresh();
        await guard.Settled;
        Assert.Equal(2, Volatile.Read(ref changes));
        Assert.Equal("Chat box", Assert.Single(guard.Report!.ShownOnTikTok).SourceName);

        // Reading doesn't send anything unless something changed.
        Assert.Empty(engine.Sets);
    }

    [Fact]
    public async Task AListenerThatFailsDoesntStopTheReport()
    {
        var engine = new ChatEngine();
        engine.Answer(new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false));
        await using var harness = await StartEngineAsync(engine);
        var logger = new CaptureLogger<TikTokChatGuard>();
        using var guard = Create(harness, new FakeStudio(), logger);
        guard.Changed += (_, _) => throw new InvalidOperationException("listener broke");

        guard.Refresh();
        await guard.Settled;

        Assert.Single(guard.Report!.ChatBoxes);
        Assert.Contains(logger.Messages, m => m.StartsWith("Warning: A chat on TikTok listener failed.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEngineThatIsntReadyIsToldAgainLater()
    {
        var engine = new ChatEngine { RefuseSetsWith = EngineStatus.NotReady };
        await using var harness = await StartEngineAsync(engine);
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        var logger = new CaptureLogger<TikTokChatGuard>();
        using var guard = Create(harness, studio, logger);

        await guard.StartAsync(TestContext.Current.CancellationToken);
        await guard.Settled;
        Assert.Single(engine.Sets);
        Assert.DoesNotContain(logger.Messages, m => m.StartsWith("Warning", StringComparison.Ordinal));

        engine.RefuseSetsWith = null;
        studio.Change(StudioAreas.Chat, _ => { });
        await guard.Settled;
        Assert.Equal(2, engine.Sets.Count);

        studio.Change(StudioAreas.Chat, _ => { });
        await guard.Settled;
        Assert.Equal(2, engine.Sets.Count);
    }

    [Fact]
    public async Task ARefusalIsWrittenDownWithoutSecrets()
    {
        var engine = new ChatEngine { RefuseSetsWith = EngineStatus.InvalidRequestField };
        await using var harness = await StartEngineAsync(engine);
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        var logger = new CaptureLogger<TikTokChatGuard>();
        using var guard = Create(harness, studio, logger);

        await guard.StartAsync(TestContext.Current.CancellationToken);
        await guard.Settled;

        Assert.Contains(logger.Messages, m => m == "Warning: The video engine refused a chat on TikTok request (EngineSetTikTokChat): Refused by the test.");
        Assert.DoesNotContain("token", logger.AllText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example_channel", logger.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutARunningEngineNothingIsAsked()
    {
        var engine = new ChatEngine();
        await using var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { Extra = engine.Handle };
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        using var guard = Create(harness, studio);
        var changes = 0;
        guard.Changed += (_, _) => Interlocked.Increment(ref changes);

        await guard.StartAsync(TestContext.Current.CancellationToken);
        guard.Refresh();
        await guard.Settled;

        Assert.Empty(engine.Sets);
        Assert.Equal(0, engine.Gets);
        Assert.Null(guard.Report);
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    [Fact]
    public async Task NothingIsSentAfterItStops()
    {
        var engine = new ChatEngine();
        await using var harness = await StartEngineAsync(engine);
        var studio = new FakeStudio();
        studio.Current.Chat.Enabled = true;
        var guard = Create(harness, studio);
        await guard.StartAsync(TestContext.Current.CancellationToken);
        await guard.Settled;
        Assert.Single(engine.Sets);

        guard.Dispose();
        guard.Dispose();
        studio.Change(StudioAreas.Chat, c => c.Box = new LayoutBox { X = 10 });
        guard.Refresh();
        await guard.Settled;
        harness.Launcher.Latest!.Crash();
        await harness.WaitForRunningEngineAsync(2);
        await guard.Settled;

        Assert.Single(engine.Sets);
        Assert.Equal(0, engine.Gets);
        await guard.StopAsync(TestContext.Current.CancellationToken);
    }

    private static TikTokChatGuard Create(EngineTestHarness harness, FakeStudio studio, CaptureLogger<TikTokChatGuard>? logger = null) =>
        new(harness.Supervisor, studio, new TestOverlay(), logger ?? new CaptureLogger<TikTokChatGuard>());

    private static async Task<EngineTestHarness> StartEngineAsync(ChatEngine engine)
    {
        var harness = new EngineTestHarness();
        harness.Launcher.DefaultPlan = new FakeEnginePlan { Extra = engine.Handle };
        try
        {
            await harness.StartRunningAsync();
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }

        return harness;
    }

    private static (double X, double Y, double Width, double Height, double Rotation) Area(JsonObject request)
    {
        var area = request["overlayChat"]!.AsObject();
        return (Number("x"), Number("y"), Number("width"), Number("height"), Number("rotation"));

        double Number(string key) => area[key]!.GetValue<double>();
    }

    private sealed class FakeStudio : IStudioStateProvider
    {
        public StudioState Current { get; } = StudioState.CreateDefault();

        public event EventHandler<StudioChangedEventArgs>? Changed;

        public void Change(string area, Action<ChatOverlaySettings> change)
        {
            change(Current.Chat);
            Changed?.Invoke(this, new StudioChangedEventArgs(area));
        }
    }

    /// <summary>The engine's side of chat on TikTok, answered the way the real engine answers.</summary>
    private sealed class ChatEngine
    {
        private readonly object _gate = new();
        private readonly List<JsonObject> _sets = [];
        private JsonObject _answer = new() { ["chatBoxes"] = new JsonArray() };
        private int _gets;

        /// <summary>Each EngineSetTikTokChat it got, refused or not.</summary>
        public IReadOnlyList<JsonObject> Sets { get { lock (_gate) return [.. _sets]; } }

        public int Gets => Volatile.Read(ref _gets);

        public int? RefuseSetsWith { get; set; }

        public void Answer(params ChatBoxInScene[] boxes)
        {
            var list = new JsonArray();
            foreach (var box in boxes)
            {
                list.Add((JsonNode)new JsonObject
                {
                    ["sceneName"] = box.SceneName,
                    ["sourceName"] = box.SourceName,
                    ["visible"] = box.Visible,
                    ["shownOnTikTok"] = box.ShownOnTikTok,
                });
            }

            lock (_gate) _answer = new JsonObject { ["chatBoxes"] = list };
        }

        public (bool Ok, int Code, string? Comment, JsonNode? Response)? Handle(string type, JsonElement data)
        {
            switch (type)
            {
                case EngineProtocol.SetTikTokChat:
                    lock (_gate) _sets.Add(JsonNode.Parse(data.GetRawText())!.AsObject());
                    return RefuseSetsWith is { } code ? (false, code, "Refused by the test.", null) : (true, EngineStatus.Success, null, null);

                case EngineProtocol.GetTikTokChat:
                    Interlocked.Increment(ref _gets);
                    lock (_gate) return (true, EngineStatus.Success, null, _answer.DeepClone());

                default:
                    return null;
            }
        }
    }
}
