using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Engine.Import.Streamlabs;

internal sealed record StreamlabsScenesOptions
{
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;
    public string AppDataFolder { get; init; } = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
    public Action<TimeSpan>? Sleep { get; init; } = static delay => Thread.Sleep(delay);
}

internal sealed class StreamlabsScenes : IStreamlabsScenes
{
    private const string ConfigOverride = "STREAMSTUDIO_SLOBS_CONFIG_DIR";
    private const string DataRoot = "STREAMSTUDIO_DATA_ROOT";

    // Streamlabs' WidgetType.ChatBox; Streamlabs never renumbers its widgets.
    private const int ChatBoxWidget = 6;
    private static readonly JsonSerializerOptions JsonOptions = new() { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip };
    private static readonly string[] GlobalAudioKeys = ["DesktopAudioDevice1", "DesktopAudioDevice2", "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4"];
    private static readonly HashSet<string> SupportedSources = new(StringComparer.Ordinal)
    {
        "browser_source", "image_source", "ffmpeg_source", "text_gdiplus", "text_ft2_source", "color_source",
        "dshow_input", "wasapi_input_capture", "wasapi_output_capture", "window_capture", "monitor_capture", "game_capture", "scene",
    };

    private readonly StreamlabsScenesOptions _options;
    private readonly ILogger<StreamlabsScenes>? _logger;

    public StreamlabsScenes(ILogger<StreamlabsScenes>? logger = null, StreamlabsScenesOptions? options = null)
    {
        _logger = logger;
        _options = options ?? new StreamlabsScenesOptions();
    }

    public IReadOnlyList<StreamlabsCollectionInfo> ListCollections()
    {
        var manifest = ReadManifest();
        if (manifest is null)
        {
            return [];
        }

        var activeId = Text(manifest, "activeId");
        var list = new List<StreamlabsCollectionInfo>();
        if (manifest["collections"] is JsonArray collections)
        {
            foreach (var entry in collections.OfType<JsonObject>())
            {
                if (Bool(entry, "deleted") == true)
                {
                    continue;
                }

                var id = Text(entry, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var name = Text(entry, "name") is { Length: > 0 } n ? n : "Scenes";
                var modified = DateTimeOffset.TryParse(Text(entry, "modified"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? when : (DateTimeOffset?)null;
                list.Add(new StreamlabsCollectionInfo(id, name, modified, string.Equals(id, activeId, StringComparison.Ordinal)));
            }
        }

        return list.OrderByDescending(c => c.IsActive).ThenByDescending(c => c.Modified ?? DateTimeOffset.MinValue).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public StreamlabsCollectionInfo? DefaultCollection()
    {
        var list = ListCollections();
        return list.FirstOrDefault(c => c.IsActive) ?? list.OrderByDescending(c => c.Modified ?? DateTimeOffset.MinValue).FirstOrDefault();
    }

    public StreamlabsConversion? Convert(string collectionId, int canvasWidth, int canvasHeight)
    {
        if (string.IsNullOrWhiteSpace(collectionId) || canvasWidth <= 0 || canvasHeight <= 0)
        {
            return null;
        }

        var info = ListCollections().FirstOrDefault(c => string.Equals(c.Id, collectionId, StringComparison.Ordinal));
        var rootFolder = CollectionsFolder();
        if (rootFolder is null)
        {
            return null;
        }

        JsonObject slobs;
        try
        {
            slobs = ReadCollectionJson(rootFolder, collectionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning(ex, "Couldn't read a Streamlabs scene collection.");
            return null;
        }

        var converter = new Converter(slobs, info?.Name ?? "Streamlabs scenes", canvasWidth, canvasHeight);
        return converter.Convert();
    }

    private JsonObject? ReadManifest()
    {
        var folder = CollectionsFolder();
        if (folder is null)
        {
            return null;
        }

        var path = Path.Combine(folder, "manifest.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return ReadJsonWithRetry(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning(ex, "Couldn't read Streamlabs scene collection manifest.");
            return null;
        }
    }

    private string? CollectionsFolder()
    {
        var overrideFolder = _options.Environment(ConfigOverride);
        if (!string.IsNullOrWhiteSpace(overrideFolder))
        {
            return Path.Combine(overrideFolder, "SceneCollections");
        }

        if (!string.IsNullOrWhiteSpace(_options.Environment(DataRoot)))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(_options.AppDataFolder) ? null : Path.Combine(_options.AppDataFolder, "slobs-client", "SceneCollections");
    }

    private JsonObject ReadCollectionJson(string folder, string id)
    {
        var main = Path.Combine(folder, id + ".json");
        if (File.Exists(main))
        {
            try
            {
                return ReadJsonWithRetry(main);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger?.LogWarning(ex, "Streamlabs collection main file was unreadable; trying backups.");
            }
        }

        foreach (var backup in BackupCandidates(folder, id))
        {
            try
            {
                return ReadJsonWithRetry(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger?.LogDebug(ex, "A Streamlabs collection backup was unreadable.");
            }
        }

        return ReadJsonWithRetry(main);
    }

    private static IEnumerable<string> BackupCandidates(string folder, string id)
    {
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        var exactBackup = Path.Combine(folder, id + ".json.bak");
        if (File.Exists(exactBackup))
        {
            yield return exactBackup;
        }

        var files = Directory.EnumerateFiles(folder, id + "*.bak", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(folder, id + "*.json", SearchOption.TopDirectoryOnly))
            .Where(p =>
            {
                var name = Path.GetFileName(p);
                return name.StartsWith(id, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, id + ".json", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(p, exactBackup, StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(File.GetLastWriteTimeUtc);
        foreach (var file in files)
        {
            yield return file;
        }
    }

    private JsonObject ReadJsonWithRetry(string path)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
                return JsonNode.Parse(stream, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject()
                    ?? throw new JsonException("The Streamlabs file was empty.");
            }
            catch (Exception ex) when (ex is IOException or JsonException && attempt < 4)
            {
                last = ex;
                _options.Sleep?.Invoke(TimeSpan.FromMilliseconds(120));
            }
        }

        throw last ?? new IOException("The Streamlabs file couldn't be read.");
    }

    private sealed class Converter
    {
        private readonly JsonObject _slobs;
        private readonly string _collectionName;
        private readonly int _canvasWidth;
        private readonly int _canvasHeight;
        private readonly NoteList _notes = new();
        private readonly Dictionary<string, JsonObject> _sourcesById = new(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonObject> _scenesById = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _namesById = new(StringComparer.Ordinal);
        private readonly HashSet<string> _unsupportedIds = new(StringComparer.Ordinal);
        private readonly NameDeduper _names = new();
        private double _scale;
        private double _offsetX;
        private double _offsetY;
        private int _sourceWidth;
        private int _sourceHeight;
        private int _nextItemId = 1;
        private bool _notedFolders;
        private double _verticalScale;
        private double _verticalOffsetX;
        private double _verticalOffsetY;
        private bool _verticalShapeDiffers;
        private bool _usedVertical;
        private bool _nestedOnTikTok;
        private bool _tikTokOnly;
        private readonly List<string> _verticalOnly = [];
        private readonly List<string> _chatOffTikTok = [];

        public Converter(JsonObject slobs, string collectionName, int canvasWidth, int canvasHeight)
        {
            _slobs = slobs;
            _collectionName = collectionName;
            _canvasWidth = canvasWidth;
            _canvasHeight = canvasHeight;
        }

        public StreamlabsConversion Convert()
        {
            (_sourceWidth, _sourceHeight) = SourceCanvas();
            var scaleX = (double)_canvasWidth / _sourceWidth;
            var scaleY = (double)_canvasHeight / _sourceHeight;
            _scale = Math.Min(scaleX, scaleY);
            _offsetX = (_canvasWidth - _sourceWidth * _scale) / 2.0;
            _offsetY = (_canvasHeight - _sourceHeight * _scale) / 2.0;
            if (Math.Abs(scaleX - scaleY) > 0.0001)
            {
                _notes.Add(ObsImportNoteKind.Changed, "Your Streamlabs canvas is a different shape, so the layout was scaled evenly and centered.");
            }

            // The vertical layout becomes TikTok's 1080x1920 picture, scaled evenly and centred the same way.
            var (verticalWidth, verticalHeight) = VerticalCanvas();
            var fitX = (double)ObsVerticalLayout.CanvasWidth / verticalWidth;
            var fitY = (double)ObsVerticalLayout.CanvasHeight / verticalHeight;
            _verticalScale = Math.Min(fitX, fitY);
            _verticalOffsetX = (ObsVerticalLayout.CanvasWidth - verticalWidth * _verticalScale) / 2.0;
            _verticalOffsetY = (ObsVerticalLayout.CanvasHeight - verticalHeight * _verticalScale) / 2.0;
            _verticalShapeDiffers = Math.Abs(fitX - fitY) > 0.0001;

            IndexInputs();
            var obsSources = new JsonArray();
            var root = new JsonObject
            {
                ["name"] = _collectionName,
                ["version"] = 2,
                ["resolution"] = new JsonObject { ["x"] = _canvasWidth, ["y"] = _canvasHeight },
                ["sources"] = obsSources,
                ["groups"] = new JsonArray(),
                ["scene_order"] = new JsonArray(),
                ["current_transition"] = "Fade",
                ["transition_duration"] = 300,
            };

            var sceneSources = new List<JsonObject>();
            foreach (var scene in SceneItems())
            {
                if (Text(scene, "id") is not { Length: > 0 } id)
                {
                    continue;
                }

                var name = _names.Unique(Text(scene, "name") is { Length: > 0 } n ? n : "Scene");
                _namesById[id] = name;
                sceneSources.Add(new JsonObject
                {
                    ["id"] = "scene",
                    ["versioned_id"] = "scene",
                    ["name"] = name,
                    ["enabled"] = true,
                    ["settings"] = new JsonObject { ["items"] = new JsonArray() },
                });
                ((JsonArray)root["scene_order"]!).Add(new JsonObject { ["name"] = name });
            }

            foreach (var source in SourceItems())
            {
                if (Text(source, "id") is not { Length: > 0 } id || Int(source, "channel") is >= 1 and <= 6)
                {
                    continue;
                }

                if (ConvertSource(source) is { } obs)
                {
                    _namesById[id] = Text(obs, "name")!;
                    obsSources.Add(obs);
                }
                else
                {
                    _unsupportedIds.Add(id);
                }
            }

            foreach (var scene in sceneSources)
            {
                var slobsScene = _scenesById.FirstOrDefault(p => string.Equals(_namesById.GetValueOrDefault(p.Key), Text(scene, "name"), StringComparison.Ordinal)).Value;
                if (slobsScene is not null)
                {
                    scene["settings"]!["items"] = ConvertSceneItems(slobsScene);
                }
                obsSources.Add(scene);
            }

            foreach (var source in SourceItems())
            {
                var channel = Int(source, "channel");
                if (channel is >= 1 and <= 6 && ConvertSource(source, globalAudio: true) is { } audio)
                {
                    root[GlobalAudioKeys[channel.GetValueOrDefault() - 1]] = audio;
                }
            }

            var firstScene = sceneSources.FirstOrDefault();
            if (firstScene is not null)
            {
                var firstName = Text(firstScene, "name");
                root["current_scene"] = firstName;
                root["current_program_scene"] = firstName;
            }

            AddVerticalNotes();
            AddFeatureNotes();
            return new StreamlabsConversion(root, _collectionName, _sourceWidth, _sourceHeight, _notes.Items);
        }

        private void IndexInputs()
        {
            foreach (var source in SourceItems())
            {
                if (Text(source, "id") is { Length: > 0 } id)
                {
                    _sourcesById[id] = source;
                }
            }

            foreach (var scene in SceneItems())
            {
                if (Text(scene, "id") is { Length: > 0 } id)
                {
                    _scenesById[id] = scene;
                }
            }
        }

        private JsonObject? ConvertSource(JsonObject source, bool globalAudio = false)
        {
            var displayKind = Text(source, "type") ?? string.Empty;
            var kind = Unversioned(displayKind);
            var name = _names.Unique(Text(source, "name") is { Length: > 0 } n ? n : kind);
            var settings = source["settings"] as JsonObject;
            var obsSettings = settings is null ? new JsonObject() : (JsonObject)settings.DeepClone();
            if (kind == "screen_capture")
            {
                kind = ConvertScreenCapture(obsSettings, name);
                if (kind is null)
                {
                    return null;
                }
            }
            else if (kind == "game_capture")
            {
                ConvertGameCaptureSettings(obsSettings, name);
            }
            else if (!SupportedSources.Contains(kind))
            {
                _notes.Add(ObsImportNoteKind.NotImported, $"“{name}” uses {FriendlyKind(kind)}, which Stream Studio doesn't include, so it wasn't copied.");
                return null;
            }

            if (string.Equals(kind, "dshow_input", StringComparison.Ordinal) && Text(obsSettings, "video_device_id") is { Length: > 0 } camera)
            {
                TurnOffCaptureCardBuffering(obsSettings, camera);
            }

            if (string.Equals(kind, "text_gdiplus", StringComparison.Ordinal) && string.Equals(Text(source, "propertiesManager"), "streamlabels", StringComparison.OrdinalIgnoreCase))
            {
                _notes.Add(ObsImportNoteKind.Action, $"“{name}” is Streamlabs text. It won't update unless Streamlabs is running.");
            }

            var obs = new JsonObject
            {
                ["id"] = kind,
                ["versioned_id"] = displayKind.EndsWith("_v3", StringComparison.Ordinal) || displayKind.EndsWith("_v2", StringComparison.Ordinal) ? displayKind : kind,
                ["name"] = name,
                ["enabled"] = true,
                ["settings"] = obsSettings,
            };
            CopyNumber(source, obs, "volume", "volume");
            CopyBool(source, obs, "muted", "muted");
            CopyNumber(source, obs, "monitoringType", "monitoring_type");
            CopyNumber(source, obs, "audioMixers", "mixers");
            if (Bool(source, "forceMono") == true)
            {
                obs["flags"] = 4;
            }
            if (source["syncOffset"] is JsonObject sync)
            {
                var sec = Long(sync, "sec") ?? 0;
                var nsec = Long(sync, "nsec") ?? 0;
                obs["sync"] = sec * 1_000_000_000L + nsec;
            }
            CopyAny(source, obs, "deinterlaceMode", "deinterlace_mode");
            CopyAny(source, obs, "deinterlaceFieldOrder", "deinterlace_field_order");
            if (ConvertFilters(source, name) is { Count: > 0 } filters)
            {
                obs["filters"] = filters;
            }
            return obs;
        }

        private string? ConvertScreenCapture(JsonObject settings, string name)
        {
            var capture = Text(settings, "capture_source_list") ?? "unset:0";
            settings.Remove("capture_source_list");
            if (capture.StartsWith("game:", StringComparison.OrdinalIgnoreCase))
            {
                settings["capture_mode"] = "any_fullscreen";
                _notes.Add(ObsImportNoteKind.Changed, capture.Equals("game:1", StringComparison.OrdinalIgnoreCase)
                    ? $"“{name}” used Streamlabs automatic game detection. It now captures any full-screen game."
                    : $"“{name}” now captures any full-screen game.");
                return "game_capture";
            }
            if (capture.StartsWith("monitor:", StringComparison.OrdinalIgnoreCase))
            {
                if (!capture.Equals("monitor:0", StringComparison.OrdinalIgnoreCase))
                {
                    _notes.Add(ObsImportNoteKind.Action, $"“{name}” may need its screen picked again.");
                }
                settings["monitor"] = IntFromText(capture[8..]) ?? 0;
                return "monitor_capture";
            }
            if (capture.StartsWith("window:", StringComparison.OrdinalIgnoreCase))
            {
                var window = Text(settings, "capture_window_line");
                if (!string.IsNullOrWhiteSpace(window))
                {
                    settings["window"] = window;
                }
                var exe = WindowExe(window);
                if (EverydayApp(exe))
                {
                    settings["cursor"] = Bool(settings, "capture_cursor") ?? true;
                    return "window_capture";
                }
                settings["capture_mode"] = "window";
                if (!string.IsNullOrWhiteSpace(window)) settings["window"] = window;
                settings["priority"] = 2;
                return "game_capture";
            }
            _notes.Add(ObsImportNoteKind.Action, $"“{name}” didn't have anything picked in Streamlabs, so it wasn't copied.");
            return null;
        }

        private void ConvertGameCaptureSettings(JsonObject settings, string name)
        {
            var mode = Text(settings, "capture_mode");
            if (string.Equals(mode, "auto", StringComparison.Ordinal) || string.Equals(mode, "hotkey", StringComparison.Ordinal))
            {
                settings["capture_mode"] = "any_fullscreen";
                _notes.Add(ObsImportNoteKind.Changed, $"“{name}” now captures any full-screen game.");
            }
        }

        private JsonArray ConvertFilters(JsonObject source, string sourceName)
        {
            var result = new JsonArray();
            if (source["filters"]?["items"] is not JsonArray filters)
            {
                return result;
            }
            foreach (var filter in filters.OfType<JsonObject>())
            {
                var displayKind = Text(filter, "type") ?? string.Empty;
                var kind = Unversioned(displayKind);
                var name = Text(filter, "name") is { Length: > 0 } n ? n : FriendlyKind(kind);
                if (!ImportableFilters.Contains(displayKind))
                {
                    _notes.Add(ObsImportNoteKind.NotImported, $"The “{name}” filter on “{sourceName}” needs {FriendlyKind(kind)}, which Stream Studio doesn't include, so it's skipped.");
                    continue;
                }
                result.Add(new JsonObject
                {
                    ["id"] = displayKind,
                    ["versioned_id"] = displayKind,
                    ["name"] = name,
                    ["enabled"] = Bool(filter, "enabled") ?? true,
                    ["settings"] = filter["settings"]?.DeepClone() ?? new JsonObject(),
                });
            }
            return result;
        }

        // Streamlabs lists a scene's nodes bottom first, folders and their children together; the folders themselves
        // aren't shown, so the items keep the list order and take their folders' hidden and locked.
        private JsonArray ConvertSceneItems(JsonObject scene)
        {
            var result = new JsonArray();
            var nodes = (scene["sceneItems"]?["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var tree = new SceneNodes(nodes, NodeMapFor(Text(scene, "id")));
            var arrangements = TikTokArrangements(nodes, tree);
            foreach (var node in nodes)
            {
                if (tree.IsVertical(node))
                {
                    continue;
                }

                if (SceneNodes.IsFolder(node))
                {
                    if (!_notedFolders)
                    {
                        _notes.Add(ObsImportNoteKind.Changed, "Folders were flattened; their sources stayed in the same stack order.");
                        _notedFolders = true;
                    }
                    continue;
                }

                if (ImportedName(node) is not { } sourceName)
                {
                    continue;
                }

                var item = Item(node, sourceName, tree.Visible(node), tree.Locked(node));
                if (arrangements.TryGetValue(node, out var arrangement))
                {
                    item["private_settings"] = new JsonObject { [EngineProtocol.TikTokArrangementKey] = arrangement };
                }

                result.Add(item);
            }
            return result;
        }

        private string? ImportedName(JsonObject node) =>
            Text(node, "sourceId") is { Length: > 0 } sourceId && !_unsupportedIds.Contains(sourceId) && _namesById.TryGetValue(sourceId, out var name) ? name : null;

        /// <summary>A scene's horizontal node id → vertical node id, from either shape Streamlabs has saved it in.</summary>
        private Dictionary<string, string> NodeMapFor(string? sceneId)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (sceneId is null || _slobs["nodeMap"] is not JsonObject nodeMap)
            {
                return result;
            }

            var forScene = (nodeMap["sceneNodeMaps"] is JsonObject maps ? maps[sceneId] : nodeMap[sceneId]) as JsonObject;
            foreach (var (horizontal, vertical) in forScene ?? [])
            {
                if (vertical is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                {
                    result[horizontal] = value.GetValue<string>();
                }
            }
            return result;
        }

        /// <summary>
        /// What TikTok shows of each horizontal item, from its twin on the vertical (phone) layout: where it is and
        /// whether it's shown. The twin is the one the node map names, or else the first one showing the same thing.
        /// In a scene with a phone layout, a Streamlabs chat box is hidden on TikTok, with a twin or without.
        /// </summary>
        private Dictionary<JsonObject, JsonObject> TikTokArrangements(List<JsonObject> nodes, SceneNodes tree)
        {
            var result = new Dictionary<JsonObject, JsonObject>(ReferenceEqualityComparer.Instance);
            var horizontals = nodes.Where(n => !tree.IsVertical(n) && !SceneNodes.IsFolder(n) && ImportedName(n) is not null).ToList();
            var verticals = nodes.Where(n => tree.IsVertical(n) && !SceneNodes.IsFolder(n) && ImportedName(n) is not null).ToList();
            var copied = new HashSet<JsonObject>(horizontals, ReferenceEqualityComparer.Instance);
            var taken = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
            var twins = new Dictionary<JsonObject, JsonObject>(ReferenceEqualityComparer.Instance);

            // The node map first, so a vertical item without an entry can't take another one's twin.
            foreach (var vertical in verticals)
            {
                if (tree.HorizontalTwin(vertical) is { } mapped && copied.Contains(mapped)
                    && string.Equals(Text(mapped, "sourceId"), Text(vertical, "sourceId"), StringComparison.Ordinal) && taken.Add(mapped))
                {
                    twins[vertical] = mapped;
                }
            }

            foreach (var vertical in verticals)
            {
                if (twins.ContainsKey(vertical))
                {
                    continue;
                }

                var sourceId = Text(vertical, "sourceId");
                if (horizontals.FirstOrDefault(h => !taken.Contains(h) && string.Equals(Text(h, "sourceId"), sourceId, StringComparison.Ordinal)) is { } same)
                {
                    taken.Add(same);
                    twins[vertical] = same;
                }
                else
                {
                    _verticalOnly.Add(ImportedName(vertical)!);
                }
            }

            foreach (var vertical in verticals)
            {
                if (!twins.TryGetValue(vertical, out var twin))
                {
                    continue;
                }

                _usedVertical = true;
                var shown = tree.Visible(vertical);
                if (shown && IsChatBox(twin))
                {
                    // Her choice: TikTok's rules for going live don't allow chat from other sites.
                    shown = false;
                    NoteChatOffTikTok(twin);
                }

                if (shown && !tree.Visible(twin))
                {
                    _tikTokOnly = true;
                }

                JsonObject? transform = null;
                if (_scenesById.ContainsKey(Text(vertical, "sourceId")!))
                {
                    // A scene inside a scene draws its own (Twitch) picture, so its phone placement wouldn't fit it.
                    _nestedOnTikTok |= shown;
                }
                else
                {
                    transform = VerticalTransform(vertical, twin);
                }

                if (transform is not null || !shown)
                {
                    var arrangement = new JsonObject();
                    if (transform is not null)
                    {
                        arrangement["transform"] = transform;
                    }

                    if (!shown)
                    {
                        arrangement["shown"] = false;
                    }

                    result[twin] = arrangement;
                }
            }

            // A chat box missing from the phone layout would follow Twitch onto TikTok, so it's hidden there too.
            if (verticals.Count > 0)
            {
                foreach (var horizontal in horizontals.Where(h => !taken.Contains(h) && IsChatBox(h)))
                {
                    result[horizontal] = new JsonObject { ["shown"] = false };
                    if (tree.Visible(horizontal))
                    {
                        NoteChatOffTikTok(horizontal);
                    }
                }
            }

            return result;
        }

        // Streamlabs' chat box, known by its widget number or its web address, never by its name.
        private bool IsChatBox(JsonObject node) =>
            Text(node, "sourceId") is { } sourceId && _sourcesById.TryGetValue(sourceId, out var source) && IsChatBoxSource(source);

        private void NoteChatOffTikTok(JsonObject node)
        {
            if (ImportedName(node) is { } name && !_chatOffTikTok.Contains(name))
            {
                _chatOffTikTok.Add(name);
            }
        }

        /// <summary>A vertical node's place on TikTok's 1080x1920 picture, in the fields the engine reads back.</summary>
        private JsonObject VerticalTransform(JsonObject vertical, JsonObject twin)
        {
            var transform = new JsonObject
            {
                ["positionX"] = Math.Clamp(Num(vertical, "x") * _verticalScale + _verticalOffsetX, -90000, 90000),
                ["positionY"] = Math.Clamp(Num(vertical, "y") * _verticalScale + _verticalOffsetY, -90000, 90000),
                ["rotation"] = (Num(vertical, "rotation") % 360 + 360) % 360,
                ["scaleX"] = Num(vertical, "scaleX", 1) * _verticalScale,
                ["scaleY"] = Num(vertical, "scaleY", 1) * _verticalScale,
                ["alignment"] = 5,
                ["boundsType"] = "OBS_BOUNDS_NONE",
            };

            // Without crop fields TikTok follows the Twitch crop, so they're only kept when the phone layout differs.
            var crop = CropOf(vertical);
            if (crop != CropOf(twin))
            {
                transform["cropLeft"] = crop.Left;
                transform["cropRight"] = crop.Right;
                transform["cropTop"] = crop.Top;
                transform["cropBottom"] = crop.Bottom;
            }

            return transform;
        }

        private JsonObject Item(JsonObject node, string sourceName, bool visible, bool locked)
        {
            // A scene inside a scene is already the new canvas size, so it keeps its own scale. Its crop is in that
            // scene's pixels, which shrank (and gained side bars if the shape changed) with the canvas.
            var nested = _scenesById.ContainsKey(Text(node, "sourceId") ?? string.Empty);
            var itemScale = nested ? 1 : _scale;
            var crop = CropOf(node);
            if (nested)
            {
                crop = (ScaledCrop(crop.Left, _offsetX), ScaledCrop(crop.Top, _offsetY), ScaledCrop(crop.Right, _offsetX), ScaledCrop(crop.Bottom, _offsetY));
            }

            var item = new JsonObject
            {
                ["name"] = sourceName,
                ["id"] = _nextItemId++,
                ["pos"] = new JsonObject { ["x"] = Num(node, "x") * _scale + _offsetX, ["y"] = Num(node, "y") * _scale + _offsetY },
                ["scale"] = new JsonObject { ["x"] = Num(node, "scaleX", 1) * itemScale, ["y"] = Num(node, "scaleY", 1) * itemScale },
                ["rot"] = Num(node, "rotation"),
                ["align"] = 5,
                ["bounds_type"] = 0,
                ["crop_left"] = crop.Left,
                ["crop_top"] = crop.Top,
                ["crop_right"] = crop.Right,
                ["crop_bottom"] = crop.Bottom,
                ["visible"] = visible,
                ["locked"] = locked,
            };

            if (EnumString(node, "scaleFilter", ["disable", "point", "bicubic", "bilinear", "lanczos", "area"]) is { } scaleFilter)
            {
                item["scale_filter"] = scaleFilter;
            }

            if (EnumString(node, "blendingMode", ["normal", "additive", "subtract", "screen", "multiply", "lighten", "darken"]) is { } blendType)
            {
                item["blend_type"] = blendType;
            }

            if (EnumString(node, "blendingMethod", ["default", "srgb_off"]) is { } blendMethod)
            {
                item["blend_method"] = blendMethod;
            }

            return item;
        }

        private void TurnOffCaptureCardBuffering(JsonObject settings, string deviceId)
        {
            var buffering = settings["buffering"] is JsonValue value && value.TryGetValue<int>(out var read) ? read : 0;
            if (buffering != 0 || !CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(deviceId)))
            {
                return;
            }

            settings["buffering"] = 2;
            _notes.Add(ObsImportNoteKind.Changed, "Turned off buffering for your capture card so its picture and sound stay in sync.");
        }

        private void AddFeatureNotes()
        {
            if (_slobs["hotkeys"] is not null) _notes.Add(ObsImportNoteKind.NotImported, "Streamlabs hotkeys weren't copied. Set the ones you need on the Shortcuts page.");
            if (_slobs["transitions"] is JsonObject transitions && transitions.Count > 0) _notes.Add(ObsImportNoteKind.Changed, "Scenes change with a fade instead of Streamlabs transitions.");
            if (_slobs["guestCam"] is JsonObject guest && guest.Count > 0) _notes.Add(ObsImportNoteKind.NotImported, "Streamlabs guest camera settings weren't copied.");
            if (_slobs["selectiveRecording"] is JsonObject selective && selective.Count > 0) _notes.Add(ObsImportNoteKind.NotImported, "Streamlabs selective recording settings weren't copied.");
        }

        private void AddVerticalNotes()
        {
            if (_usedVertical)
            {
                _notes.Add(ObsImportNoteKind.Changed, "Your vertical (phone) layout came across as what TikTok viewers see. To change it, open Studio, turn on “Move and resize” and pick TikTok.");
                if (_verticalShapeDiffers)
                {
                    _notes.Add(ObsImportNoteKind.Changed, "Your vertical (phone) layout is a different shape from TikTok's picture, so it was scaled evenly and centered.");
                }
            }

            if (_nestedOnTikTok)
            {
                _notes.Add(ObsImportNoteKind.Changed, "On TikTok, a scene inside another scene shows the middle of its Twitch picture, not its vertical (phone) layout.");
            }

            if (_chatOffTikTok.Count > 0)
            {
                var names = _chatOffTikTok.Select(n => $"“{n}”").ToList();
                var which = names.Count == 1 ? names[0] + " is" : string.Join(", ", names[..^1]) + " and " + names[^1] + " are";
                _notes.Add(ObsImportNoteKind.Changed, which + " hidden on TikTok, because TikTok's rules for going live don't allow chat from other sites. Nothing changes on Twitch.");
            }

            if (_tikTokOnly)
            {
                _notes.Add(ObsImportNoteKind.Changed, "Some things showed only on your vertical (phone) layout. They stay hidden on TikTok too, as they are on Twitch.");
            }

            foreach (var name in _verticalOnly)
            {
                _notes.Add(ObsImportNoteKind.NotImported, $"“{name}” was only on your vertical (phone) layout, so it wasn't copied.");
            }
        }

        private (int Width, int Height) VerticalCanvas()
        {
            var vertical = _slobs["baseResolutions"]?["vertical"] as JsonObject;
            var width = Int(vertical, "baseWidth") ?? Int(vertical, "width") ?? 720;
            var height = Int(vertical, "baseHeight") ?? Int(vertical, "height") ?? 1280;
            return (Math.Max(1, width), Math.Max(1, height));
        }

        private int ScaledCrop(int crop, double offset) => (int)Math.Max(0, Math.Round(crop * _scale + offset, MidpointRounding.AwayFromZero));

        private (int Width, int Height) SourceCanvas()
        {
            var horizontal = _slobs["baseResolutions"]?["horizontal"] as JsonObject;
            var baseResolution = _slobs["baseResolution"] as JsonObject;
            var src = horizontal ?? baseResolution;
            var width = Int(src, "baseWidth") ?? Int(src, "width") ?? 1920;
            var height = Int(src, "baseHeight") ?? Int(src, "height") ?? 1080;
            return (Math.Max(1, width), Math.Max(1, height));
        }

        private IEnumerable<JsonObject> SourceItems() => _slobs["sources"]?["items"] is JsonArray array ? array.OfType<JsonObject>() : [];
        private IEnumerable<JsonObject> SceneItems() => _slobs["scenes"]?["items"] is JsonArray array ? array.OfType<JsonObject>() : [];
    }

    /// <summary>
    /// One Streamlabs scene's nodes: which folder each sits in (a folder lists its children; folders inside folders
    /// also name their parent) and which are on the vertical (phone) layout.
    /// </summary>
    private sealed class SceneNodes
    {
        private readonly Dictionary<string, JsonObject> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _parents = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _horizontalOf = new(StringComparer.Ordinal);

        public SceneNodes(IReadOnlyList<JsonObject> nodes, IReadOnlyDictionary<string, string> nodeMap)
        {
            foreach (var node in nodes)
            {
                if (Text(node, "id") is { Length: > 0 } id)
                {
                    _byId.TryAdd(id, node);
                }
            }

            foreach (var folder in nodes.Where(IsFolder))
            {
                if (Text(folder, "id") is not { Length: > 0 } folderId || folder["childrenIds"] is not JsonArray children)
                {
                    continue;
                }

                foreach (var child in children)
                {
                    if (child is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { } childId && childId != folderId)
                    {
                        _parents.TryAdd(childId, folderId);
                    }
                }
            }

            foreach (var node in nodes)
            {
                if (Text(node, "id") is { Length: > 0 } id && Text(node, "parentId") is { Length: > 0 } parentId && parentId != id)
                {
                    _parents.TryAdd(id, parentId);
                }
            }

            foreach (var (horizontal, vertical) in nodeMap)
            {
                _horizontalOf.TryAdd(vertical, horizontal);
            }
        }

        public static bool IsFolder(JsonObject node) => string.Equals(Text(node, "sceneNodeType"), "folder", StringComparison.Ordinal);

        public bool IsVertical(JsonObject node) => Text(node, "display") is { } display
            ? display.Equals("vertical", StringComparison.OrdinalIgnoreCase)
            : Text(node, "id") is { } id && _horizontalOf.ContainsKey(id);

        public JsonObject? HorizontalTwin(JsonObject vertical) =>
            Text(vertical, "id") is { } id && _horizontalOf.TryGetValue(id, out var twinId) && _byId.TryGetValue(twinId, out var twin) ? twin : null;

        public bool Visible(JsonObject node) => (Bool(node, "visible") ?? true) && Folders(node).All(f => Bool(f, "visible") ?? true);

        public bool Locked(JsonObject node) => (Bool(node, "locked") ?? false) || Folders(node).Any(f => Bool(f, "locked") ?? false);

        private IEnumerable<JsonObject> Folders(JsonObject node)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var id = Text(node, "id");
            while (id is not null && seen.Add(id) && _parents.TryGetValue(id, out var parentId) && _byId.TryGetValue(parentId, out var parent) && IsFolder(parent))
            {
                yield return parent;
                id = parentId;
            }
        }
    }

    private sealed class NameDeduper
    {
        private readonly Dictionary<string, int> _seen = new(StringComparer.OrdinalIgnoreCase);
        public string Unique(string name)
        {
            if (!_seen.TryGetValue(name, out var count))
            {
                _seen[name] = 1;
                return name;
            }
            count++;
            _seen[name] = count;
            return $"{name} ({count.ToString(CultureInfo.InvariantCulture)})";
        }
    }

    private sealed class NoteList
    {
        private readonly List<ObsImportNote> _items = [];
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        public IReadOnlyList<ObsImportNote> Items => _items;
        public void Add(ObsImportNoteKind kind, string text)
        {
            if (_seen.Add(text)) _items.Add(new ObsImportNote(kind, text));
        }
    }

    private static string? Text(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
    private static bool? Bool(JsonObject? obj, string name) => obj?[name] is JsonValue value ? value.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
    private static int? Int(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<int>(out var i) ? i : null;
    private static long? Long(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<long>(out var i) ? i : null;
    private static double Num(JsonObject? obj, string name, double fallback = 0) => obj?[name] is JsonValue value && value.TryGetValue<double>(out var d) ? d : fallback;
    private static string? EnumString(JsonObject? obj, string name, string[] values) =>
        Int(obj, name) is { } index && index >= 0 && index < values.Length ? values[index] : null;
    private static (int Left, int Top, int Right, int Bottom) CropOf(JsonObject node)
    {
        var crop = node["crop"] as JsonObject;
        static int Side(JsonObject? crop, string side) => (int)Math.Clamp(Math.Round(Num(crop, side), MidpointRounding.AwayFromZero), 0, 100000);
        return (Side(crop, "left"), Side(crop, "top"), Side(crop, "right"), Side(crop, "bottom"));
    }
    private static int? IntFromText(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    // A widget saves its number, sometimes as text; a plain web page can show the chat box too.
    private static bool IsChatBoxSource(JsonObject source)
    {
        if (!string.Equals(Unversioned(Text(source, "type") ?? string.Empty), "browser_source", StringComparison.Ordinal))
        {
            return false;
        }

        var manager = Text(source, "propertiesManager");
        var widgetSettings = source["propertiesManagerSettings"] as JsonObject;
        var widget = Int(widgetSettings, "widgetType") ?? (Text(widgetSettings, "widgetType") is { } text ? IntFromText(text.Trim()) : null);
        return ((manager is null || manager.Equals("widget", StringComparison.OrdinalIgnoreCase)) && widget == ChatBoxWidget)
            || WebAddressSecrets.IsStreamlabsChatBox(Text(source["settings"] as JsonObject, "url"));
    }

    private static void CopyNumber(JsonObject from, JsonObject to, string source, string target) { if (from[source] is JsonValue value && value.GetValueKind() == JsonValueKind.Number) to[target] = value.DeepClone(); }
    private static void CopyBool(JsonObject from, JsonObject to, string source, string target) { if (from[source] is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) to[target] = value.DeepClone(); }
    private static void CopyAny(JsonObject from, JsonObject to, string source, string target) { if (from[source] is { } value) to[target] = value.DeepClone(); }
    private static string Unversioned(string kind) { var index = kind.LastIndexOf("_v", StringComparison.Ordinal); return index > 0 && kind[(index + 2)..].All(char.IsDigit) ? kind[..index] : kind; }
    private static string? WindowExe(string? window) => string.IsNullOrWhiteSpace(window) ? null : window.Split(':').LastOrDefault()?.Trim().ToLowerInvariant();
    private static bool EverydayApp(string? exe) => exe is not null && (exe.Contains("chrome") || exe.Contains("msedge") || exe.Contains("firefox") || exe.Contains("discord") || exe.Contains("obs") || exe.Contains("streamlabs") || exe.Contains("explorer") || exe.Contains("chat") || exe.Contains("slack") || exe.Contains("teams"));
    private static string FriendlyKind(string kind) => kind switch
    {
        "openvr_capture" => "VR capture",
        "liv_capture" => "LIV capture",
        "ndi_source" => "NDI video",
        "vlc_source" => "VLC video",
        "soundtrack_source" => "Twitch Soundtrack",
        "mediasoupconnector" => "guest camera video",
        "spout_capture" => "Spout capture",
        "smart_browser_source" => "a Streamlabs smart browser source",
        "vst_filter" => "a VST plugin",
        "face_mask_filter" => "Streamlabs face masks",
        _ => kind.Replace('_', ' '),
    };
}
