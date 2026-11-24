using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.History;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Undo and redo of scene, source and item changes on the real built-in engine, which numbers a scene's items from 1 again
/// when a deleted scene comes back. Everything taken back must leave the scenes, items, order, transforms, visibility and both
/// pictures (normal and TikTok) exactly as they were; hiding one thing and undoing it must change only that thing.
/// </summary>
public sealed class EngineUndoE2ETests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    private static readonly string[] Names = ["Show", "Other"];

#pragma warning disable xUnit1069
    [Fact(Timeout = 600000)]
    public async Task EverythingUndoesAndRedoesToTheSameScenesItemsAndPictures()
    {
        await DeviceSharingE2ETests.RunAsync(async (controller, studio, ct) =>
        {
            using var temp = new TempFile(Convert.FromBase64String(Png));
            await BuildAsync(controller, studio, ct);
            await studio.SwitchToSceneAsync("Other", ct);

            var kept = new KeptLog<UndoHistory>();
            using var history = new UndoHistory(TimeProvider.System, kept, () => studio.SessionGeneration);
            var map = new EngineMap(() => studio.SessionGeneration);
            using var layout = new LayoutHistory(studio, TimeProvider.System, new KeptLog<LayoutHistory>(), null, history, map);
            var changes = new EngineChanges(studio, history, map);

            var start = await SnapshotAsync(controller, ct);
            Assert.Equal(["Alpha", "Charlie", "Bravo"], start.Items["Show"]);
            Save("engine-undo-1-start", start);

            await changes.AddSourceAsync("Show", new ObsNewSource(ObsNewSourceType.Picture, "Logo", FilePath: temp.Path, Placement: ObsLayoutPreset.CameraSmallTopRight), null, ct);
            await changes.SetItemEnabledAsync("Show", Id(studio, "Show", "Bravo"), false, ct);
            await changes.RenameSourceAsync("Alpha", "Apple", ct);
            await changes.RemoveItemAsync("Show", Id(studio, "Show", "Charlie"), ct);
            await changes.RemoveSceneAsync("Show", ct);
            var end = await SnapshotAsync(controller, ct);
            Assert.DoesNotContain("Show", end.Items.Keys);
            Assert.Equal(5, history.UndoItems.Count);

            for (var cycle = 0; cycle < 2; cycle++)
            {
                for (var i = 0; i < 5; i++) { var r = await history.UndoAsync(ct); Assert.True(r.Done, kept.Describe("undo " + i, r)); }
                var undone = await SnapshotAsync(controller, ct);
                Save("engine-undo-2-undone", undone);
                AssertSame(start, undone);

                for (var i = 0; i < 5; i++) { var r = await history.RedoAsync(ct); Assert.True(r.Done, kept.Describe("redo " + i, r)); }
                var redone = await SnapshotAsync(controller, ct);
                Save("engine-undo-3-redone", redone);
                AssertSame(end, redone);
            }

            for (var i = 0; i < 5; i++) { var r = await history.UndoAsync(ct); Assert.True(r.Done, kept.Describe("final undo " + i, r)); }
            AssertSame(start, await SnapshotAsync(controller, ct));

            // Hiding one thing, then another, then taking back just the first changes exactly that one.
            await changes.SetItemEnabledAsync("Show", Id(studio, "Show", "Bravo"), false, ct);
            await changes.SetItemEnabledAsync("Show", Id(studio, "Show", "Charlie"), false, ct);
            var hidden = await SnapshotAsync(controller, ct);
            var hid = history.UndoItems.Single(i => i.Description.Contains("Bravo", StringComparison.Ordinal));
            var one = await history.UndoEntryAsync(hid.Id, ct);
            Assert.True(one.Done, kept.Describe("undo one", one));
            var after = await SnapshotAsync(controller, ct);
            Assert.Equal(Enabled(start, "Show", "Bravo"), Enabled(after, "Show", "Bravo"));
            Assert.Equal(Enabled(hidden, "Show", "Charlie"), Enabled(after, "Show", "Charlie"));
            Assert.False(Enabled(after, "Show", "Charlie"));
            Assert.Equal(hidden.Items["Other"], after.Items["Other"]);
            Assert.Equal(hidden.Details["Other"], after.Details["Other"]);
        });
    }

    private static bool Enabled(Snapshot s, string scene, string source) =>
        s.Details[scene].Single(d => d.StartsWith(source + "|", StringComparison.Ordinal)).Split('|')[2] == "True";

    private static int Id(ObsStudioService studio, string scene, string source) =>
        studio.State.FindScene(scene)!.Items.Single(i => i.SourceName == source).Id;

    private static void AssertSame(Snapshot expected, Snapshot actual)
    {
        Assert.Equal(expected.Items.Keys.OrderBy(k => k), actual.Items.Keys.OrderBy(k => k));
        foreach (var scene in expected.Items.Keys)
        {
            Assert.Equal(expected.Items[scene], actual.Items[scene]);
            Assert.Equal(expected.Details[scene], actual.Details[scene]);
            Assert.True(expected.Pictures[scene] == actual.Pictures[scene], $"The picture of {scene} changed.");
            Assert.True(expected.TikTokPictures[scene] == actual.TikTokPictures[scene], $"The TikTok picture of {scene} changed.");
        }
    }

    private sealed record Snapshot(Dictionary<string, string[]> Items, Dictionary<string, string[]> Details, Dictionary<string, string> Pictures, Dictionary<string, string> TikTokPictures);

    // Item numbers are left out: they are allowed to change, what each item shows and how is not.
    private static async Task<Snapshot> SnapshotAsync(ObsController controller, CancellationToken ct)
    {
        var scenes = (await controller.RequestAsync("GetSceneList", new JsonObject(), ct)).GetProperty("scenes").EnumerateArray().Select(s => s.GetProperty("sceneName").GetString()!).ToArray();
        var items = new Dictionary<string, string[]>();
        var details = new Dictionary<string, string[]>();
        var pictures = new Dictionary<string, string>();
        var tikTok = new Dictionary<string, string>();
        foreach (var scene in scenes)
        {
            var list = (await controller.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = scene }, ct)).GetProperty("sceneItems").EnumerateArray().OrderBy(i => i.GetProperty("sceneItemIndex").GetInt32()).ToArray();
            items[scene] = list.Select(i => i.GetProperty("sourceName").GetString()!).ToArray();
            var lines = new List<string>();
            foreach (var item in list)
            {
                var request = new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = item.GetProperty("sceneItemId").GetInt32() };
                var blend = (await controller.RequestAsync("GetSceneItemBlendMode", request, ct)).GetProperty("sceneItemBlendMode").GetString();
                var extras = (await controller.RequestAsync("GetSceneItemExtras", request, ct)).ToString();
                lines.Add(string.Join('|', item.GetProperty("sourceName").GetString(), item.GetProperty("sceneItemIndex").GetInt32(), item.GetProperty("sceneItemEnabled").GetBoolean(), item.GetProperty("sceneItemLocked").GetBoolean(), item.GetProperty("sceneItemTransform").ToString(), blend, extras));
            }

            details[scene] = [.. lines];
            pictures[scene] = (await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = scene, ["imageFormat"] = "png", ["imageWidth"] = 320, ["imageHeight"] = 180 }, ct)).GetProperty("imageData").GetString()!;
            tikTok[scene] = (await controller.RequestAsync("EngineTestTikTokScreenshot", new JsonObject { ["sceneName"] = scene, ["imageWidth"] = 180 }, ct)).GetProperty("imageData").GetString()!;
        }

        return new Snapshot(items, details, pictures, tikTok);
    }

    private static void Save(string name, Snapshot snapshot)
    {
        var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        foreach (var (scene, picture) in snapshot.Pictures) Write(Path.Combine(folder, $"{name}-{scene}-main.png"), picture);
        foreach (var (scene, picture) in snapshot.TikTokPictures) Write(Path.Combine(folder, $"{name}-{scene}-tiktok.png"), picture);

        static void Write(string path, string data)
        {
            var comma = data.IndexOf(',', StringComparison.Ordinal);
            File.WriteAllBytes(path, Convert.FromBase64String(comma >= 0 ? data[(comma + 1)..] : data));
        }
    }

    // Three coloured sources of different sizes, one with a TikTok placement, reordered, with one taken out and put in again
    // so the item numbers have gaps.
    private static async Task BuildAsync(ObsController controller, ObsStudioService studio, CancellationToken ct)
    {
        foreach (var scene in Names) await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = scene }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Alpha", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF2040C0L, 900, 500), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Temp", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF000000L, 10, 10), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Bravo", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF30A050L, 500, 400), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Show", ["inputName"] = "Charlie", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFFC07020L, 300, 300), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Other", ["inputName"] = "Delta", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF802080L, 1920, 1080), ["sceneItemEnabled"] = true }, ct);

        await controller.RequestAsync("RemoveSceneItem", new JsonObject { ["sceneName"] = "Show", ["sceneItemId"] = await ItemAsync(controller, "Show", "Temp", ct) }, ct);
        var charlie = await ItemAsync(controller, "Show", "Charlie", ct);
        await Style(controller, "Show", await ItemAsync(controller, "Show", "Alpha", ct), 0, 0, 1.0, null, ct);
        await Style(controller, "Show", await ItemAsync(controller, "Show", "Bravo", ct), 700, 300, 1.0, Tiktok(60, 80, 0.6), ct);
        await Style(controller, "Show", charlie, 1400, 700, 1.2, null, ct);
        // Alpha on the bottom, then Charlie, then Bravo on top.
        await controller.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = "Show", ["sceneItemId"] = charlie, ["sceneItemIndex"] = 1 }, ct);
        await controller.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = "Show", ["sceneItemId"] = await ItemAsync(controller, "Show", "Bravo", ct), ["sceneItemIndex"] = 2 }, ct);
        await controller.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = "Show", ["sceneItemId"] = await ItemAsync(controller, "Show", "Alpha", ct), ["sceneItemIndex"] = 0 }, ct);
        await studio.RefreshAsync(ct);
    }

    private static async Task<int> ItemAsync(ObsController controller, string scene, string source, CancellationToken ct) =>
        (await controller.RequestAsync("GetSceneItemId", new JsonObject { ["sceneName"] = scene, ["sourceName"] = source }, ct)).GetProperty("sceneItemId").GetInt32();

    private static async Task Style(ObsController controller, string scene, int id, double x, double y, double scale, JsonObject? tiktok, CancellationToken ct)
    {
        await controller.RequestAsync("SetSceneItemTransform", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id, ["sceneItemTransform"] = new JsonObject { ["positionX"] = x, ["positionY"] = y, ["scaleX"] = scale, ["scaleY"] = scale } }, ct);
        if (tiktok is not null) await controller.RequestAsync("SetSceneItemExtras", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id, ["sceneItemTikTok"] = tiktok }, ct);
    }

    private static JsonObject Color(long color, int width, int height) => new() { ["color"] = color, ["width"] = width, ["height"] = height };

    private static JsonObject Tiktok(double x, double y, double scale) => new()
    {
        ["transform"] = new JsonObject { ["positionX"] = x, ["positionY"] = y, ["scaleX"] = scale, ["scaleY"] = scale },
        ["shown"] = true,
    };

    private sealed class TempFile : IDisposable
    {
        public TempFile(byte[] bytes)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ss-engine-undo-" + Guid.NewGuid().ToString("N") + ".png");
            File.WriteAllBytes(Path, bytes);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }
}
