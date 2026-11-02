using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Streamlabs;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.IntegrationTests.Streamlabs;

public sealed class StreamlabsImportE2ETests
{
    private const string FakeToken = "FAKE0TOKEN0abcdefghijklmnop0123456789";

    [Fact(Timeout = 300000)]
    public async Task StreamlabsImportDryRunLoadsSafeSourcesAndKeepsSecretsOutOfFiles()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run Streamlabs import end-to-end tests.");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var root = Path.Combine(Path.GetTempPath(), "ss040-slobs-e2e-" + Guid.NewGuid().ToString("N"));
        var slobs = Path.Combine(root, "fake-appdata", "slobs-client");
        var paths = AppPaths.ForRoot(Path.Combine(root, "data"));
        paths.EnsureCreated();
        var ct = TestContext.Current.CancellationToken;
        Process? engineProcess = null;
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;
        var provider = Services(paths).BuildServiceProvider();
        try
        {
            WriteFixture(slobs);
            var beforeHashes = Snapshot(slobs);
            var scenesBefore = "{\"name\":\"Before\",\"sources\":[],\"scene_order\":[],\"version\":2}";
            Directory.CreateDirectory(Path.GetDirectoryName(paths.EngineScenesFile)!);
            await File.WriteAllTextAsync(paths.EngineScenesFile, scenesBefore, ct);

            var reader = new StreamlabsScenes(null, new StreamlabsScenesOptions { Environment = key => key == "STREAMSTUDIO_SLOBS_CONFIG_DIR" ? slobs : null, AppDataFolder = Path.Combine(root, "unused-appdata"), Sleep = _ => { } });
            var conversion = reader.Convert(reader.DefaultCollection()!.Id, 1280, 720)!;
            Assert.Contains(conversion.Notes, n => n.Text.Contains("vertical", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(conversion.Notes, n => n.Text.Contains("Folders were flattened", StringComparison.Ordinal));
            Assert.DoesNotContain(FakeToken, string.Join("\n", conversion.Notes), StringComparison.Ordinal);

            var protectedFull = WebAddressSecrets.ProtectCollection((JsonObject)conversion.ObsCollection.DeepClone());
            var protectedText = protectedFull.ToJsonString();
            Assert.DoesNotContain(FakeToken, protectedText, StringComparison.Ordinal);
            Assert.Contains("ss_secret_url", protectedText, StringComparison.Ordinal);
            Assert.Contains("game_capture", protectedText, StringComparison.Ordinal);
            Assert.Contains("dshow_input", protectedText, StringComparison.Ordinal);

            var safeToLoad = KeepOnlySafeEngineSources((JsonObject)conversion.ObsCollection.DeepClone());
            EngineSettingsFile.WriteAtomically(paths.EngineScenesFile, WebAddressSecrets.ProtectCollection(safeToLoad).ToJsonString());
            Assert.DoesNotContain(FakeToken, await File.ReadAllTextAsync(paths.EngineScenesFile, ct), StringComparison.Ordinal);

            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            using var http = new HttpClient();
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(obsZip, null, ct);
            var relay = new FakeRelay();
            var secrets = new FakeSecrets();
            supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(ct);
            controller = new ObsController(settings, secrets, relay, new FakeOverlay(), provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var status = await controller.ConnectAsync(ct);
            Assert.True(status.State == ObsConnectionState.Connected, status.Error);
            engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
            _ = engineProcess.SafeHandle;

            var inputs = await controller.RequestAsync("GetInputList", null, ct);
            var list = inputs.GetProperty("inputs").EnumerateArray().ToList();
            var inputSummary = string.Join(", ", list.Select(i => $"{i.GetProperty("inputName").GetString()}:{i.GetProperty("inputKind").GetString()}"));
            Assert.True(list.Any(i => i.GetProperty("inputName").GetString() == "Alert box"), inputSummary);
            Assert.True(list.Any(i => i.GetProperty("inputName").GetString() == "Color"), inputSummary);
            Assert.True(list.Any(i => i.GetProperty("inputName").GetString() == "Text"), inputSummary);
            Assert.DoesNotContain(list, i => i.GetProperty("inputKind").GetString() is "dshow_input" or "game_capture" or "monitor_capture" or "window_capture" or "wasapi_input_capture" or "wasapi_output_capture");

            var widget = await controller.RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = "Alert box" }, ct);
            var widgetSettings = widget.GetProperty("inputSettings");
            Assert.Equal("", widgetSettings.GetProperty("url").GetString());
            Assert.True(widgetSettings.GetProperty("ss_url_private").GetBoolean());
            Assert.Equal("Streamlabs alert box", widgetSettings.GetProperty("ss_url_label").GetString());

            EngineSettingsFile.WriteAtomically(paths.EngineScenesFile, scenesBefore);
            Assert.Equal(scenesBefore, await File.ReadAllTextAsync(paths.EngineScenesFile, ct));
            Assert.Equal(beforeHashes, Snapshot(slobs));
        }
        finally
        {
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            if (engineProcess is not null) engineProcess.Dispose();
            // The log file stays open until the logging provider closes, so close it before deleting the folder.
            await provider.DisposeAsync();
            for (var i = 0; i < 10 && Directory.Exists(root); i++)
            {
                try { Directory.Delete(root, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
        }
    }

    [Fact]
    public void RealDataDryRunPrintsOnlyCountsAndTypes()
    {
        var source = Environment.GetEnvironmentVariable("STREAMSTUDIO_DRYRUN_SLOBS_DIR");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(source), "Set STREAMSTUDIO_DRYRUN_SLOBS_DIR to a copied slobs-client folder to run the safe dry run.");
        var root = Path.Combine(Path.GetTempPath(), "ss040-slobs-dryrun-" + Guid.NewGuid().ToString("N"));
        try
        {
            var copy = Path.Combine(root, "slobs-client");
            CopyDirectory(source!, copy);
            PrintDryRun(copy, TestContext.Current.TestOutputHelper);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SyntheticDryRunOutputContainsNoNamesUrlsTokensOrPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss040-slobs-dryrun-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var slobs = Path.Combine(root, "slobs-client");
            WriteFixture(slobs, withSoundChannels: true);
            var lines = PrintDryRun(slobs, null);
            var text = string.Join("\n", lines);
            Assert.Contains("collections: 2 (copied the active one)", text, StringComparison.Ordinal);
            Assert.Contains("  browser_source: 1", text, StringComparison.Ordinal);
            Assert.Contains("  Streamlabs alert box: 1", text, StringComparison.Ordinal);
            Assert.Contains("  0 = Streamlabs alert box: 1", text, StringComparison.Ordinal);
            Assert.Contains("  game: 1", text, StringComparison.Ordinal);
            Assert.Contains("  capture card, sound mode 2: 1", text, StringComparison.Ordinal);
            Assert.Contains("  mask_filter_v2: 1", text, StringComparison.Ordinal);
            Assert.Contains("  DesktopAudioDevice1 = wasapi_output_capture, default device, 0 filters: 1", text, StringComparison.Ordinal);
            Assert.Contains("  AuxAudioDevice1 = wasapi_input_capture, picked device, 1 filters: 1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-mic", text, StringComparison.Ordinal);
            Assert.Contains("vertical nodes: 1", text, StringComparison.Ordinal);
            Assert.Contains("TikTok layout: 1 placed, 0 hidden on TikTok, 2 follow the Twitch picture", text, StringComparison.Ordinal);
            Assert.Contains("scene items: 4, folders: 1", text, StringComparison.Ordinal);
            Assert.DoesNotContain(FakeToken, text, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("streamlabs.com", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(root, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Gameplay", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AVerMedia", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Fake", text, StringComparison.Ordinal);
            Assert.Equal("“…” uses VR capture (…), see <path> and <link>", RedactNames("“My Cam” uses VR capture (Cam 1), see C:\\Fake\\a.png and https://streamlabs.com/x/" + FakeToken));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static List<string> PrintDryRun(string slobs, ITestOutputHelper? output)
    {
        var reader = new StreamlabsScenes(null, new StreamlabsScenesOptions { Environment = key => key == "STREAMSTUDIO_SLOBS_CONFIG_DIR" ? slobs : null, AppDataFolder = "unused", Sleep = _ => { } });
        var infos = reader.ListCollections();
        var chosen = reader.DefaultCollection()!;
        var conversion = reader.Convert(chosen.Id, 1920, 1080)!;
        var sources = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().ToList();
        var original = OriginalCollection(slobs, chosen.Id);
        var originalSources = (original["sources"]?["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var originalNodes = (original["scenes"]?["items"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(s => (s["sceneItems"]?["items"] as JsonArray ?? []).OfType<JsonObject>()).ToList();
        var webPages = originalSources.Where(s => Text(s, "type")?.StartsWith("browser_source", StringComparison.Ordinal) == true).ToList();
        var videoDevices = originalSources.Where(s => Text(s, "type")?.StartsWith("dshow_input", StringComparison.Ordinal) == true).Select(s => s["settings"] as JsonObject).ToList();
        var tikTok = sources.Where(s => Text(s, "id") == "scene")
            .SelectMany(s => (s["settings"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(i => i["private_settings"]?[EngineProtocol.TikTokArrangementKey] as JsonObject)
            .ToList();

        var lines = new List<string>
        {
            $"collections: {infos.Count} (copied the {(chosen.IsActive ? "active" : "newest")} one)",
            $"canvas: {conversion.SourceCanvasWidth}x{conversion.SourceCanvasHeight} -> 1920x1080 (scale {Math.Min(1920.0 / conversion.SourceCanvasWidth, 1080.0 / conversion.SourceCanvasHeight):0.###})",
            $"scenes: {sources.Count(s => Text(s, "id") == "scene")}",
            $"scene items: {originalNodes.Count(n => Text(n, "sceneNodeType") != "folder")}, folders: {originalNodes.Count(n => Text(n, "sceneNodeType") == "folder")}",
            $"vertical nodes: {originalNodes.Count(n => string.Equals(Text(n, "display"), "vertical", StringComparison.OrdinalIgnoreCase))}",
            $"TikTok layout: {tikTok.Count(a => a?["transform"] is JsonObject)} placed, {tikTok.Count(a => a?["shown"] is JsonValue shown && shown.GetValueKind() == JsonValueKind.False)} hidden on TikTok, {tikTok.Count(a => a is null)} follow the Twitch picture",
        };
        Section(lines, "Streamlabs source types:", originalSources.Select(s => Text(s, "type") ?? "(none)"));
        Section(lines, "source types after copying:", sources.Select(s => Text(s, "id")!));
        Section(lines, "sound channels after copying:", conversion.ObsCollection.Where(p => p.Key.Contains("AudioDevice", StringComparison.Ordinal) && p.Value is JsonObject)
            .Select(p => $"{p.Key} = {Text((JsonObject)p.Value!, "id")}"
                + (Text(p.Value!["settings"] as JsonObject, "device_id") is null or "default" ? ", default device" : ", picked device")
                + $", {(p.Value!["filters"] as JsonArray)?.Count ?? 0} filters"));
        Section(lines, "web pages by label:", webPages.Select(s => WebPageKind(s["settings"] as JsonObject)));
        Section(lines, "widget numbers:", webPages.Where(s => Int(s["propertiesManagerSettings"] as JsonObject, "widgetType") is not null)
            .Select(s => $"{Int(s["propertiesManagerSettings"] as JsonObject, "widgetType")} = {WebPageKind(s["settings"] as JsonObject)}"));
        Section(lines, "screen capture modes:", originalSources.Where(s => Text(s, "type") == "screen_capture")
            .Select(s => Text(s["settings"] as JsonObject, "capture_source_list") is { Length: > 0 } mode ? mode.Split(':')[0] : "nothing picked"));
        Section(lines, "video devices:", videoDevices.Select(s => (CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(Text(s, "video_device_id"))) ? "capture card" : "camera")
            + $", sound mode {Int(s, "audio_output_mode")?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default"}"
            + (Bool(s, "use_custom_audio_device") == true ? ", own sound device" : string.Empty)));
        Section(lines, "filter types:", originalSources.SelectMany(s => (s["filters"]?["items"] as JsonArray ?? []).OfType<JsonObject>()).Select(f => Text(f, "type") ?? "(none)"));
        Section(lines, "notes (names hidden):", conversion.Notes.Select(n => n.Kind + ": " + RedactNames(n.Text)));
        foreach (var line in lines) output?.WriteLine(line);
        return lines;
    }

    private static void Section(List<string> lines, string title, IEnumerable<string> values)
    {
        lines.Add(title);
        lines.AddRange(values.GroupBy(v => v, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"  {g.Key}: {g.Count()}"));
    }

    // A web page is described only by the friendly name Stream Studio shows for it, never by its address.
    private static string WebPageKind(JsonObject? settings)
    {
        if (Bool(settings, "is_local_file") == true) return "file on this PC";
        var url = Text(settings, "url");
        if (string.IsNullOrWhiteSpace(url)) return "no address";
        return WebAddressSecrets.IsPrivateUrl(url) ? WebAddressSecrets.LabelForUrl(url) : "public web page";
    }

    private static JsonObject OriginalCollection(string slobs, string id)
    {
        var path = Path.Combine(slobs, "SceneCollections", id + ".json");
        return JsonNode.Parse(File.ReadAllText(File.Exists(path) ? path : path + ".bak"))!.AsObject();
    }

    // Notes quote her source names and can mention files, links or devices; the dry run reports only what kind of thing it was.
    private static string RedactNames(string text)
    {
        text = Regex.Replace(text, @"https?://\S+", "<link>", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"[A-Za-z]:\\\S*", "<path>");
        text = Regex.Replace(text, "“[^”]*”", "“…”");
        return Regex.Replace(text, @"\([^)]*\)", "(…)");
    }

    private static JsonObject KeepOnlySafeEngineSources(JsonObject collection)
    {
        // Sound channels would open a real microphone or speaker in the engine, so they never reach it from a test.
        foreach (var key in collection.Select(p => p.Key).Where(k => k.Contains("AudioDevice", StringComparison.Ordinal)).ToList())
        {
            collection.Remove(key);
        }

        var safeKinds = new HashSet<string>(["scene", "browser_source", "image_source", "color_source", "color_source_v3", "text_gdiplus", "text_gdiplus_v3", "text_ft2_source"], StringComparer.Ordinal);
        var sources = collection["sources"]!.AsArray().OfType<JsonObject>().Where(s => safeKinds.Contains(s["id"]!.GetValue<string>())).Select(s =>
        {
            var copy = (JsonObject)s.DeepClone();
            copy.Remove("filters");
            return (JsonNode)copy;
        }).ToArray();
        collection["sources"] = new JsonArray(sources);
        foreach (var scene in sources.OfType<JsonObject>().Where(s => s["id"]!.GetValue<string>() == "scene"))
        {
            var items = scene["settings"]!["items"]!.AsArray().OfType<JsonObject>().Where(i => sources.OfType<JsonObject>().Any(s => s["name"]!.GetValue<string>() == i["name"]!.GetValue<string>())).Select(i => (JsonNode)i.DeepClone()).ToArray();
            scene["settings"]!["items"] = new JsonArray(items);
        }
        return collection;
    }

    private static void WriteFixture(string slobs, bool withSoundChannels = false)
    {
        var dir = Path.Combine(slobs, "SceneCollections");
        Directory.CreateDirectory(dir);
        var manifest = new JsonObject
        {
            ["activeId"] = "main",
            ["collections"] = new JsonArray(
                new JsonObject { ["id"] = "old", ["name"] = "Old", ["deleted"] = false, ["modified"] = "2026-01-01T00:00:00Z" },
                new JsonObject { ["id"] = "main", ["name"] = "Main", ["deleted"] = false, ["modified"] = "2026-02-01T00:00:00Z" })
        };
        File.WriteAllText(Path.Combine(dir, "manifest.json"), manifest.ToJsonString());
        File.WriteAllText(Path.Combine(dir, "old.json"), Collection("Old").ToJsonString());
        var main = Collection("Main");
        if (withSoundChannels)
        {
            var items = main["sources"]!["items"]!.AsArray();
            items.Add(Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" }, channel: 1));
            var mic = Source("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "{0.0.1.00000000}.{fake-mic}" }, channel: 3);
            mic["filters"] = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["name"] = "Noise", ["type"] = "noise_suppress_filter_v2", ["settings"] = new JsonObject(), ["enabled"] = true }) };
            items.Add(mic);
        }

        File.WriteAllText(Path.Combine(dir, "main.json"), main.ToJsonString());
    }

    private static JsonObject Collection(string name) => new()
    {
        ["baseResolution"] = new JsonObject { ["baseWidth"] = 1920, ["baseHeight"] = 1080 },
        ["nodeMap"] = new JsonObject { ["scene-1"] = new JsonObject { ["item-alert"] = "item-alert-v" } },
        ["sources"] = new JsonObject { ["items"] = new JsonArray(
            Source("Alert box", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/alert-box/v3/" + FakeToken, ["width"] = 800, ["height"] = 600 }, 0, filters: true),
            Source("Picture", "image_source", new JsonObject { ["file"] = "C:\\Fake\\picture.png" }),
            Source("Color", "color_source_v3", new JsonObject { ["color"] = 0xFF336699, ["width"] = 1280, ["height"] = 720 }),
            Source("Text", "text_gdiplus_v3", new JsonObject { ["text"] = "hello" }),
            Source("Capture Card", "dshow_input", new JsonObject { ["video_device_id"] = "AVerMedia GC573:\\?\\usb#fake", ["audio_output_mode"] = 2 }),
            Source("Game", "screen_capture", new JsonObject { ["capture_source_list"] = "game:1" })) },
        ["scenes"] = new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["id"] = "scene-1", ["name"] = name, ["sceneItems"] = new JsonObject { ["items"] = new JsonArray(
                new JsonObject { ["id"] = "folder", ["name"] = "Folder", ["sceneNodeType"] = "folder", ["childrenIds"] = new JsonArray("item-alert"), ["visible"] = true, ["locked"] = false },
                new JsonObject { ["id"] = "item-alert", ["sourceId"] = "src-Alert box", ["sceneNodeType"] = "item", ["parentId"] = "folder", ["x"] = 10, ["y"] = 20, ["scaleX"] = 1, ["scaleY"] = 1, ["visible"] = true, ["scaleFilter"] = 4, ["blendingMode"] = 3, ["blendingMethod"] = 1 },
                new JsonObject { ["id"] = "item-alert-v", ["sourceId"] = "src-Alert box", ["sceneNodeType"] = "item", ["display"] = "vertical", ["x"] = 0, ["y"] = 0, ["scaleX"] = 1, ["scaleY"] = 1, ["visible"] = true },
                new JsonObject { ["id"] = "item-color", ["sourceId"] = "src-Color", ["sceneNodeType"] = "item", ["x"] = 0, ["y"] = 0, ["scaleX"] = 1, ["scaleY"] = 1, ["visible"] = true },
                new JsonObject { ["id"] = "item-text", ["sourceId"] = "src-Text", ["sceneNodeType"] = "item", ["x"] = 30, ["y"] = 40, ["scaleX"] = 1, ["scaleY"] = 1, ["visible"] = true }) } }) },
    };

    private static JsonObject Source(string name, string type, JsonObject settings, int? widgetType = null, bool filters = false, int? channel = null)
    {
        var source = new JsonObject { ["id"] = "src-" + name, ["name"] = name, ["type"] = type, ["settings"] = settings };
        if (channel is { } c) source["channel"] = c;
        if (widgetType is { } w) source["propertiesManagerSettings"] = new JsonObject { ["widgetType"] = w };
        if (filters) source["filters"] = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["name"] = "Mask", ["type"] = "mask_filter_v2", ["settings"] = new JsonObject(), ["enabled"] = true }) };
        return source;
    }

    private static string? Text(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static bool? Bool(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
    private static int? Int(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<int>(out var i) ? i : null;
    private static string RequiredFile(string name, string description)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(value) || !File.Exists(value), $"Set {name} to {description}.");
        return value!;
    }

    private static Dictionary<string, (string Hash, DateTime LastWrite)> Snapshot(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(root, p), p => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))), File.GetLastWriteTimeUtc(p)), StringComparer.OrdinalIgnoreCase);
    private static void CopyDirectory(string source, string target) { Directory.CreateDirectory(target); foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) { var dest = Path.Combine(target, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(file, dest); } }
    private static ServiceCollection Services(AppPaths paths) { var services = new ServiceCollection(); services.AddStreamStudioMasking(); services.AddLogging(b => b.AddStreamStudioLogging(paths)); return services; }

    private sealed class FakeOverlay : IOverlayInfo
    {
        public string OverlayUrl => "http://127.0.0.1:19620/overlay";
        public int Port => 19620;
        public bool PortChanged => false;
        public int ObsClientCount => 0;
        public int BrowserClientCount => 0;
        public event EventHandler? Changed { add { } remove { } }
        public void ResetOverlayLink() { }
    }
    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status { get; } = RelayStatus.Initial;
        public string ObsServerUrl => "rtmp://127.0.0.1:19620";
        public string ObsStreamKey => "unused";
        public DateTimeOffset? LiveSince => null;
        public event EventHandler? StatusChanged { add { } remove { } }
        public event EventHandler? Changed { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("x264", "x264", false, null));
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, "0 kbps");
    }
}
