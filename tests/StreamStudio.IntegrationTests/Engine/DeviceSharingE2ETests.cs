using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Sharing one device on the real built-in engine. Two colour sources with the same settings stand in for two copies of
/// one camera: sharing must leave both the normal picture and the TikTok picture of every scene pixel for pixel as they
/// were, keep every item's settings, and Undo must put it all back.
/// </summary>
public sealed class DeviceSharingE2ETests
{
    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];
    private static readonly string[] Scenes = ["Chat", "Game", "Both"];
    private const string Keep = "Capture card";
    private const string Copy = "Capture card 2";

    [Fact]
    public async Task SharingKeepsEveryPictureAndItemSettingAndUndoPutsItBack()
    {
        await RunAsync(async (controller, studio, ct) =>
        {
            await BuildScenesAsync(controller, studio, ct);
            var before = await SnapshotAsync(controller, ct);
            Assert.Contains(Copy, before.Items.Values.SelectMany(v => v));

            var duplicate = new ObsDuplicateDevice(Keep, [Copy], false);
            var share = await studio.ShareDeviceAsync(duplicate, cancellationToken: ct);

            var shared = await SnapshotAsync(controller, ct);
            Assert.DoesNotContain(Copy, shared.Items.Values.SelectMany(v => v));
            Assert.DoesNotContain(studio.State.Inputs, i => i.Name == Copy);
            Assert.Equal(Normalised(before.Items), Normalised(shared.Items));
            Assert.Equal(before.Pictures, shared.Pictures);
            Assert.Equal(before.TikTokPictures, shared.TikTokPictures);

            await studio.UnshareDeviceAsync(share, ct);

            var undone = await SnapshotAsync(controller, ct);
            Assert.Contains(studio.State.Inputs, i => i.Name == Copy);
            Assert.Equal(before.Items, undone.Items);
            Assert.Equal(before.Pictures, undone.Pictures);
            Assert.Equal(before.TikTokPictures, undone.TikTokPictures);
        });
    }

    [Fact]
    public async Task RemovingAnItemAndPuttingItBackKeepsItsBlendScaleFilterAndTikTokPlacement()
    {
        await RunAsync(async (controller, studio, ct) =>
        {
            await BuildScenesAsync(controller, studio, ct);
            var before = await SnapshotAsync(controller, ct);
            var id = await ItemIdAsync(controller, "Game", Copy, ct);

            var recipe = await studio.RemoveItemAsync("Game", id, ct);
            await studio.RestoreItemAsync(recipe, ct);

            var after = await SnapshotAsync(controller, ct);
            Assert.Equal(before.Items["Game"], after.Items["Game"]);
            Assert.Equal(before.Details["Game"].Select(d => d[(d.IndexOf('|') + 1)..]), after.Details["Game"].Select(d => d[(d.IndexOf('|') + 1)..]));
            Assert.Equal(before.TikTokPictures["Game"], after.TikTokPictures["Game"]);
        });
    }

    [Fact]
    public async Task TheItemExtrasRequestsRejectUnknownValuesAndANullPlacementClearsIt()
    {
        await RunAsync(async (controller, studio, ct) =>
        {
            await BuildScenesAsync(controller, studio, ct);
            var id = await ItemIdAsync(controller, "Chat", Copy, ct);
            var item = new JsonObject { ["sceneName"] = "Chat", ["sceneItemId"] = id };

            await Assert.ThrowsAsync<ObsRequestException>(() => controller.RequestAsync("SetSceneItemBlendMode", Merge(item, ["sceneItemBlendMode"], ["OBS_BLEND_SPARKLE"]), ct));
            await Assert.ThrowsAsync<ObsRequestException>(() => controller.RequestAsync("SetSceneItemExtras", Merge(item, ["sceneItemScaleFilter"], ["OBS_SCALE_SPARKLE"]), ct));

            var extras = await controller.RequestAsync("GetSceneItemExtras", item, ct);
            Assert.Equal(JsonValueKind.Object, extras.GetProperty("sceneItemTikTok").ValueKind);

            await controller.RequestAsync("SetSceneItemExtras", JsonNode.Parse("""{"sceneName":"Chat","sceneItemId":%ID%,"sceneItemTikTok":null}""".Replace("%ID%", id.ToString()))!.AsObject(), ct);
            extras = await controller.RequestAsync("GetSceneItemExtras", item, ct);
            Assert.Equal(JsonValueKind.Null, extras.GetProperty("sceneItemTikTok").ValueKind);
        });
    }

    private static JsonObject Merge(JsonObject item, string[] keys, string[] values)
    {
        var copy = (JsonObject)item.DeepClone();
        for (var i = 0; i < keys.Length; i++) copy[keys[i]] = values[i];
        return copy;
    }

    private static Dictionary<string, string[]> Normalised(Dictionary<string, string[]> items) =>
        items.ToDictionary(p => p.Key, p => p.Value.Select(n => n == Copy ? Keep : n).ToArray());

    private sealed record Snapshot(
        Dictionary<string, string[]> Items,
        Dictionary<string, string[]> Details,
        Dictionary<string, string> Pictures,
        Dictionary<string, string> TikTokPictures);

    private static async Task<Snapshot> SnapshotAsync(ObsController controller, CancellationToken ct)
    {
        var items = new Dictionary<string, string[]>();
        var details = new Dictionary<string, string[]>();
        var pictures = new Dictionary<string, string>();
        var tikTok = new Dictionary<string, string>();
        foreach (var scene in Scenes)
        {
            var list = (await controller.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = scene }, ct)).GetProperty("sceneItems").EnumerateArray().ToArray();
            items[scene] = list.Select(i => i.GetProperty("sourceName").GetString()!).ToArray();
            var lines = new List<string>();
            foreach (var item in list)
            {
                var request = new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = item.GetProperty("sceneItemId").GetInt32() };
                var blend = (await controller.RequestAsync("GetSceneItemBlendMode", request, ct)).GetProperty("sceneItemBlendMode").GetString();
                var extras = (await controller.RequestAsync("GetSceneItemExtras", request, ct)).ToString();
                lines.Add(string.Join('|', item.GetProperty("sceneItemId").GetInt32(), item.GetProperty("sceneItemIndex").GetInt32(), item.GetProperty("sceneItemEnabled").GetBoolean(), item.GetProperty("sceneItemLocked").GetBoolean(), item.GetProperty("sceneItemTransform").ToString(), blend, extras));
            }

            details[scene] = [.. lines];
            pictures[scene] = (await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = scene, ["imageFormat"] = "png", ["imageWidth"] = 320, ["imageHeight"] = 180 }, ct)).GetProperty("imageData").GetString()!;
            tikTok[scene] = (await controller.RequestAsync("EngineTestTikTokScreenshot", new JsonObject { ["sceneName"] = scene, ["imageWidth"] = 180 }, ct)).GetProperty("imageData").GetString()!;
        }

        return new Snapshot(items, details, pictures, tikTok);
    }

    private static async Task<int> ItemIdAsync(ObsController controller, string scene, string source, CancellationToken ct) =>
        (await controller.RequestAsync("GetSceneItemId", new JsonObject { ["sceneName"] = scene, ["sourceName"] = source }, ct)).GetProperty("sceneItemId").GetInt32();

    private static async Task BuildScenesAsync(ObsController controller, ObsStudioService studio, CancellationToken ct)
    {
        foreach (var scene in Scenes) await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = scene }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Chat", ["inputName"] = "Back", ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF204060L, 1920, 1080), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Chat", ["inputName"] = Keep, ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF30A050L, 400, 300), ["sceneItemEnabled"] = true }, ct);
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Chat", ["inputName"] = Copy, ["inputKind"] = "color_source_v3", ["inputSettings"] = Color(0xFF30A050L, 400, 300), ["sceneItemEnabled"] = true }, ct);
        foreach (var scene in new[] { "Game", "Both" }) await AddAsync(controller, scene, "Back", ct);

        // Chat shows the kept source and a copy; Game shows only the copy (so the copy's last item goes);
        // Both shows both copies with different set-ups.
        await StyleAsync(controller, "Chat", Keep, ct, x: 100, y: 80, scale: 1.0, blend: "OBS_BLEND_NORMAL", filter: "OBS_SCALE_BICUBIC", tiktok: null, locked: false, enabled: true);
        await StyleAsync(controller, "Chat", Copy, ct, x: 900, y: 500, scale: 0.75, blend: "OBS_BLEND_ADDITIVE", filter: "OBS_SCALE_POINT", tiktok: Tiktok(40, 60, 0.5, shown: true), locked: true, enabled: true, cropLeft: 40);
        var game = await AddAsync(controller, "Game", Copy, ct);
        await StyleItemAsync(controller, "Game", game, ct, x: 300, y: 200, scale: 1.5, blend: "OBS_BLEND_SCREEN", filter: "OBS_SCALE_LANCZOS", tiktok: Tiktok(10, 900, 0.8, shown: false), locked: false, enabled: false);
        var bothKeep = await AddAsync(controller, "Both", Keep, ct);
        await StyleItemAsync(controller, "Both", bothKeep, ct, x: 0, y: 0, scale: 0.5, blend: "OBS_BLEND_MULTIPLY", filter: "OBS_SCALE_AREA", tiktok: Tiktok(300, 300, 0.3, shown: true), locked: false, enabled: true);
        var bothCopy = await AddAsync(controller, "Both", Copy, ct);
        await StyleItemAsync(controller, "Both", bothCopy, ct, x: 1000, y: 600, scale: 0.9, blend: "OBS_BLEND_LIGHTEN", filter: "OBS_SCALE_BILINEAR", tiktok: null, locked: true, enabled: true);
        await controller.RequestAsync("SetSceneItemIndex", new JsonObject { ["sceneName"] = "Both", ["sceneItemId"] = bothCopy, ["sceneItemIndex"] = 1 }, ct);
        await studio.RefreshAsync(ct);
    }

    private static JsonObject Color(long color, int width, int height) => new() { ["color"] = color, ["width"] = width, ["height"] = height };

    private static JsonObject Tiktok(double x, double y, double scale, bool shown) => new()
    {
        ["transform"] = new JsonObject { ["positionX"] = x, ["positionY"] = y, ["scaleX"] = scale, ["scaleY"] = scale },
        ["shown"] = shown,
    };

    private static async Task<int> AddAsync(ObsController controller, string scene, string source, CancellationToken ct) =>
        (await controller.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = scene, ["sourceName"] = source, ["sceneItemEnabled"] = true }, ct)).GetProperty("sceneItemId").GetInt32();

    private static async Task StyleAsync(ObsController controller, string scene, string source, CancellationToken ct, double x, double y, double scale, string blend, string filter, JsonObject? tiktok, bool locked, bool enabled, int cropLeft = 0) =>
        await StyleItemAsync(controller, scene, await ItemIdAsync(controller, scene, source, ct), ct, x, y, scale, blend, filter, tiktok, locked, enabled, cropLeft);

    private static async Task StyleItemAsync(ObsController controller, string scene, int id, CancellationToken ct, double x, double y, double scale, string blend, string filter, JsonObject? tiktok, bool locked, bool enabled, int cropLeft = 0)
    {
        var item = new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id };
        await controller.RequestAsync("SetSceneItemTransform", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id, ["sceneItemTransform"] = new JsonObject { ["positionX"] = x, ["positionY"] = y, ["scaleX"] = scale, ["scaleY"] = scale, ["cropLeft"] = cropLeft } }, ct);
        await controller.RequestAsync("SetSceneItemBlendMode", Merge(item, ["sceneItemBlendMode"], [blend]), ct);
        var extras = Merge(item, ["sceneItemScaleFilter"], [filter]);
        if (tiktok is not null) extras["sceneItemTikTok"] = tiktok.DeepClone();
        await controller.RequestAsync("SetSceneItemExtras", extras, ct);
        if (locked) await controller.RequestAsync("SetSceneItemLocked", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id, ["sceneItemLocked"] = true }, ct);
        if (!enabled) await controller.RequestAsync("SetSceneItemEnabled", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = id, ["sceneItemEnabled"] = false }, ct);
    }

    internal static async Task RunAsync(Func<ObsController, ObsStudioService, CancellationToken, Task> body)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the device sharing end-to-end test.");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var ct = TestContext.Current.CancellationToken;
        Environment.SetEnvironmentVariable("STREAMSTUDIO_TEST_TIKTOK_HOOKS", "1");
        var root = Path.Combine(Path.GetTempPath(), "ss-share-engine-e2e-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var provider = Services(paths);
        using var http = new HttpClient();
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;
        ObsStudioService? studio = null;
        Process? engineProcess = null;
        try
        {
            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(obsZip, null, ct);
            var relay = new FakeRelay();
            var overlay = new FakeOverlay(TestPorts.Next(new HashSet<int>()));
            supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(ct);
            controller = new ObsController(settings, new FakeSecrets(), relay, overlay, provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var connected = await controller.ConnectAsync(ct);
            Assert.True(connected.BuiltInEngine, connected.Error);
            engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
            studio = new ObsStudioService(controller, settings, overlay, provider.GetRequiredService<ILogger<ObsStudioService>>());
            await studio.RefreshAsync(ct);
            await body(controller, studio, ct);
        }
        finally
        {
            studio?.Dispose();
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            foreach (var leftover in ProcessesUnder(root)) { Stop(leftover); leftover.Dispose(); }
            engineProcess?.Dispose();
            await provider.DisposeAsync();
            DeleteFolder(root);
            Environment.SetEnvironmentVariable("STREAMSTUDIO_TEST_TIKTOK_HOOKS", null);
        }
    }

    private static ServiceProvider Services(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    private static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    private static void Stop(Process process) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } }
    private static List<Process> ProcessesUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (var name in EngineProcessNames)
        foreach (var process in Process.GetProcessesByName(name))
        {
            string? file = null;
            try { file = process.MainModule?.FileName; } catch { }
            if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) found.Add(process); else process.Dispose();
        }
        return found;
    }
    private static void DeleteFolder(string folder) { for (var i = 0; i < 10 && Directory.Exists(folder); i++) { try { Directory.Delete(folder, true); } catch { Thread.Sleep(500); } } }

    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }
    private sealed class FakeOverlay(int port) : IOverlayInfo { public string OverlayUrl => $"http://127.0.0.1:{port}/overlay?token=device-sharing-test"; public int Port => port; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed { add { } remove { } } public void ResetOverlayLink() { } }
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged { add { } remove { } } public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => "stream-123?sign=fake";
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
