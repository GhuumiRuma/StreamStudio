using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Events;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>Requests of the engine's own (named "Engine…"): setting up, the preview and devices.</summary>
internal sealed partial class EngineSession
{
    private void RegisterEngine()
    {
        _router.Add(EngineProtocol.Initialize, Initialize, RouteFlags.AnyTime | RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetEventSubscriptions, SetEventSubscriptions, RouteFlags.AnyTime | RouteFlags.Hidden);
        _router.Add(EngineProtocol.AttachPreview, AttachPreview, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetPreviewActive, SetPreviewActive, RouteFlags.AnyTime | RouteFlags.Hidden);
        _router.Add(EngineProtocol.SaveCollection, SaveCollection, RouteFlags.Hidden);
        _router.Add(EngineProtocol.GetDevices, GetDevices, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetMonitoringDevice, SetMonitoringDevice, RouteFlags.Hidden);
        _router.Add(EngineProtocol.GetMonitoringDevice, GetMonitoringDevice, RouteFlags.Hidden);
    }

    // --- Setting up ----------------------------------------------------------------------------------------

    private JsonNode? Initialize(RequestArgs args)
    {
        if (_runtime is not null)
        {
            throw new RequestFailure(EngineStatus.CannotAct, "The video engine is already set up.");
        }

        var protocol = args.Long("protocolVersion", 0, int.MaxValue);
        if (protocol != EngineProtocol.Version)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField,
                $"This engine speaks protocol version {EngineProtocol.Version}, not {protocol}. Please reinstall Stream Studio.");
        }

        var collection = args.Object("collection");
        var collectionPath = FullPath(collection, "path");
        var backupDirectory = FullPath(collection, "backupDirectory");
        var settingsPath = FullPath(args.Data, "settingsPath");

        VideoSettings? defaultVideo = null;
        List<KeyValuePair<(string Category, string Name), string>>? profileDefaults = null;
        if (args.OptionalObject("defaults", allowEmpty: true) is { } defaults)
        {
            if (defaults.TryGetProperty("video", out var video) && video.ValueKind == JsonValueKind.Object)
            {
                defaultVideo = EngineSettings.VideoFromJson(RequestRouter.ToNode(video))
                    ?? throw new RequestFailure(EngineStatus.InvalidRequestField, "The default video settings aren't valid.");
            }

            if (defaults.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object)
            {
                profileDefaults = ReadProfileDefaults(profile);
            }
        }

        if (args.OptionalObject("stream", allowEmpty: true) is { } stream)
        {
            var server = stream.TryGetProperty("server", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var key = stream.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (server is not null && !IsLoopbackRtmp(server))
            {
                throw new RequestFailure(EngineStatus.InvalidRequestField, "The built-in engine only streams to Stream Studio's relay on this PC.");
            }

            if (!string.IsNullOrEmpty(key))
            {
                RelayService.RegisterSecret(key);
            }

            _streamServer = server;
            _streamKey = string.IsNullOrEmpty(key) ? null : key;
        }

        var createAudioDefaults = args.OptionalObject("audio", allowEmpty: true) is { } audio
            && audio.TryGetProperty("createDefaults", out var create) && create.ValueKind == JsonValueKind.True;
        if (args.Contains("eventSubscriptions"))
        {
            _subscriptions = (int)args.Long("eventSubscriptions", 0, int.MaxValue);
        }

        var notices = new List<string>();
        _dataDirectory = _arguments.DataDirectory ?? Path.GetDirectoryName(settingsPath);
        _settings = EngineSettings.Load(settingsPath, defaultVideo ?? VideoSettings.Default, profileDefaults);

        var layout = RuntimeLayout.FromBinDirectory(ObsRuntime.EngineDirectory);
        if (layout.FindMissingFile() is { } missing)
        {
            throw new RequestFailure(EngineStatus.GenericError, $"The video engine is missing {missing}. Run Stream Studio's setup again to repair it.");
        }

        var runtime = new ObsRuntime(layout, Path.Combine(_dataDirectory ?? ObsRuntime.EngineDirectory, "plugin_config"));
        _runtime = runtime;
        try
        {
            runtime.Start(_settings.Video);
        }
        catch (EngineStartupException ex)
        {
            EngineLog.Current.Error(Category, $"libobs didn't start: {ex.Message}");
            throw new RequestFailure(EngineStatus.GenericError, ex.Message);
        }

        var nvenc = runtime.EncoderTypes.Contains(StreamOutput.NvencEncoderId);
        _settings.SetEncoderDefaults(nvenc);

        _collection = new SceneCollection();
        _collection.ProgramChanged += OnProgramChanged;
        _collection.PreviewChanged += OnPreviewChanged;
        _collection.StudioModeChanged += OnStudioModeChanged;
        _collection.SceneListChanged += OnSceneListChanged;
        _store = new CollectionStore(collectionPath, backupDirectory, action => _dispatcher.Post(_ => action(), null), BuildCollectionJson);

        var (summary, fromBackup) = LoadCollection(notices, createAudioDefaults);
        ApplySavedMonitoringDevice(notices);

        _bridge = new EventBridge(this, _dispatcher);
        _bridge.Start();
        _meters = new VolumeMeters(this);
        _initialized = true;
        UpdateMeters();
        SampleCpu();

        var modules = new JsonArray();
        foreach (var module in runtime.Modules)
        {
            modules.Add((JsonNode)new JsonObject { ["name"] = module.Name, ["loaded"] = module.Loaded, ["detail"] = module.Describe() });
        }

        var noticeArray = new JsonArray();
        foreach (var notice in notices)
        {
            noticeArray.Add((JsonNode?)notice);
        }

        return new JsonObject
        {
            ["obsVersion"] = ObsRuntime.LoadedVersion,
            ["protocolVersion"] = EngineProtocol.Version,
            ["modules"] = modules,
            ["gameCapture"] = runtime.GameCapture?.ToJson(),
            ["nvencAvailable"] = nvenc,
            ["videoEncoder"] = StreamOutput.PickVideoEncoder(runtime.EncoderTypes, _settings.Quality.Encoder),
            ["video"] = EngineSettings.VideoToJson(_settings.Video),
            ["collection"] = new JsonObject
            {
                ["name"] = _collection.Name,
                ["scenes"] = summary.Scenes,
                ["inputs"] = summary.Inputs,
                ["createdDefault"] = summary.CreatedDefaultScene,
                ["fromBackup"] = fromBackup is null ? null : Path.GetFileName(fromBackup),
                ["unsupported"] = FindUnsupported(),
            },
            ["notices"] = noticeArray,
        };
    }

    /// <summary>
    /// The loaded sources and filters libobs kept as placeholders because no loaded plugin makes them, so the app can
    /// say which parts of copied scenes won't show.
    /// </summary>
    internal static JsonArray FindUnsupported()
    {
        var result = new JsonArray();
        var seen = new HashSet<nint>();
        var sources = ObsEnum.Sources();
        var scenes = ObsEnum.Scenes();
        try
        {
            foreach (var source in sources.Concat(scenes))
            {
                if (!seen.Add(source.Handle))
                {
                    continue;
                }

                var name = ObsObjects.Name(source.Handle);
                if (!IsUsableKind(source.Handle))
                {
                    result.Add((JsonNode)new JsonObject { ["source"] = name, ["kind"] = ObsObjects.UnversionedKind(source.Handle) });
                }

                var filters = ObsEnum.Filters(source.Handle);
                try
                {
                    foreach (var filter in filters)
                    {
                        if (!IsUsableKind(filter.Handle))
                        {
                            result.Add((JsonNode)new JsonObject
                            {
                                ["source"] = name,
                                ["kind"] = ObsObjects.UnversionedKind(filter.Handle),
                                ["filter"] = ObsObjects.Name(filter.Handle),
                            });
                        }
                    }
                }
                finally
                {
                    ObsEnum.DisposeAll(filters);
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(sources);
            ObsEnum.DisposeAll(scenes);
        }

        return result;
    }

    // libobs registers no type for a placeholder, so its kind has no display name.
    private static bool IsUsableKind(nint source)
    {
        var kind = ObsObjects.Kind(source);
        return kind.Length > 0 && Obs.obs_source_get_display_name(kind) != 0;
    }

    private static string FullPath(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } path)
        {
            throw new RequestFailure(EngineStatus.MissingRequestField, $"Your request is missing the `{key}` field.");
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, $"The field `{key}` must be a full path.");
        }

        return path;
    }

    private static List<KeyValuePair<(string Category, string Name), string>> ReadProfileDefaults(JsonElement profile)
    {
        var list = new List<KeyValuePair<(string Category, string Name), string>>();
        foreach (var category in profile.EnumerateObject())
        {
            if (category.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var entry in category.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String)
                {
                    list.Add(new((category.Name, entry.Name), entry.Value.GetString()!));
                }
            }
        }

        return list;
    }

    private string? BuildCollectionJson()
    {
        if (_loading || _collection is null || _settings is null)
        {
            return null;
        }

        var video = _settings.Video;
        return _collection.BuildSaveJson((uint)video.BaseWidth, (uint)video.BaseHeight);
    }

    private (CollectionLoadSummary Summary, string? FromBackup) LoadCollection(List<string> notices, bool createAudioDefaults)
    {
        var store = _store!;
        var collection = Collection;
        var video = Settings.Video;
        var read = store.Read();
        notices.AddRange(read.Notices);
        var createdDefault = false;
        CollectionLoadSummary summary = default;
        _loading = true;
        try
        {
            if (read.Root is { } root)
            {
                try
                {
                    summary = collection.Load(root, (uint)video.BaseWidth, (uint)video.BaseHeight, Settings.StudioMode);
                }
                catch (Exception ex)
                {
                    EngineLog.Current.Error(Category, "The saved scenes couldn't be loaded.", ex);
                    var kept = SetAside(read.FromBackup ?? store.FilePath);
                    notices.Add(kept is null
                        ? "Your saved scenes couldn't be opened, so Stream Studio started with a fresh scene."
                        : $"Your saved scenes couldn't be opened, so Stream Studio started with a fresh scene. The old file was kept as {Path.GetFileName(kept)}.");
                    collection.Clear();
                    collection.CreateDefault(createAudioDefaults);
                    createdDefault = true;
                }
            }
            else
            {
                collection.CreateDefault(createAudioDefaults);
                createdDefault = true;
            }
        }
        finally
        {
            _loading = false;
        }

        if (createdDefault)
        {
            summary = new CollectionLoadSummary(collection.Scenes.Count, 0, true, true);
            store.SaveNow();
        }

        return (summary, read.FromBackup);
    }

    private static string? SetAside(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var target = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}-unloadable-{stamp}.json");
            File.Copy(path, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EngineLog.Current.Error(Category, "The unloadable scenes file couldn't be copied aside.", ex);
            return null;
        }
    }

    private void ApplySavedMonitoringDevice(List<string> notices)
    {
        if (Settings.MonitoringDevice is not { } device)
        {
            return;
        }

        if (!ObsRuntime.GetMonitoringDevices().Exists(d => string.Equals(d.Id, device.Id, StringComparison.OrdinalIgnoreCase)))
        {
            notices.Add($"The headphones you picked for listening in ({device.Name}) aren't connected, so you'll hear things through your default speakers for now.");
            return;
        }

        if (!Obs.obs_set_audio_monitoring_device(device.Name, device.Id))
        {
            notices.Add($"Stream Studio couldn't switch listening in to {device.Name}, so you'll hear things through your default speakers.");
        }
    }

    private JsonNode? SetEventSubscriptions(RequestArgs args)
    {
        _subscriptions = (int)args.Long("eventSubscriptions", 0, int.MaxValue);
        UpdateMeters();
        return null;
    }

    private JsonNode? SaveCollection(RequestArgs args) => new JsonObject { ["saved"] = _store?.SaveNow() ?? false };

    // --- Preview -------------------------------------------------------------------------------------------

    private unsafe JsonNode? AttachPreview(RequestArgs args)
    {
        var handle = args.Long("handle", 1, long.MaxValue);
        var width = (int)args.Long("width", 16, 3840);
        var height = (int)args.Long("height", 16, 2160);
        var length = args.Long("length", 1, long.MaxValue);
        if (length < PreviewBufferLayout.TotalSize(width, height))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "The preview buffer is too small for that picture size.");
        }

        DetachPreview();
        var memory = PreviewMemory.FromHandle((nint)handle, length);
        try
        {
            _previewWriter = new PreviewBufferWriter(memory.Pointer, memory.Length, width, height);
        }
        catch
        {
            memory.Dispose();
            throw;
        }

        _previewMemory = memory;
        RecreateRenderer();
        return new JsonObject { ["width"] = _renderer?.Width ?? 0, ["height"] = _renderer?.Height ?? 0 };
    }

    private void DetachPreview()
    {
        _renderer?.Dispose();
        _renderer = null;
        _previewWriter = null;
        _previewMemory?.Dispose();
        _previewMemory = null;
    }

    private unsafe void RecreateRenderer()
    {
        _renderer?.Dispose();
        _renderer = null;
        _tiktokPreviewTwin = 0;
        if (_previewWriter is not { } writer || _runtime is not { Started: true })
        {
            return;
        }

        ObsVideoInfo info;
        if (!Obs.obs_get_video_info(&info))
        {
            return;
        }

        // Arranging TikTok's picture: the preview shows that scene's TikTok picture, standing up.
        var tiktok = TikTokPreviewScene() is var scene and not 0 ? _verticalPicture.Get(scene) : 0;
        if (tiktok != 0)
        {
            info.BaseWidth = VerticalPicture.Width;
            info.BaseHeight = VerticalPicture.Height;
        }

        var renderer = new PreviewRenderer(writer, info);
        if (tiktok != 0)
        {
            renderer.SetSource(tiktok);
            _tiktokPreviewTwin = tiktok;
        }
        else if (_collection is { StudioMode: true, Preview: var preview } && preview != 0)
        {
            renderer.SetSource(preview);
        }

        renderer.Start();
        _renderer = renderer;
        ApplyPreviewActive();
    }

    private void ApplyPreviewActive()
    {
        if (_renderer is { } renderer)
        {
            renderer.Paused = !_previewActive;
        }

        _previewWriter?.SetActive(_previewActive);
    }

    private JsonNode? SetPreviewActive(RequestArgs args)
    {
        _previewActive = args.Bool("active");
        ApplyPreviewActive();
        return null;
    }

    // --- Devices -------------------------------------------------------------------------------------------

    private JsonNode? GetDevices(RequestArgs args)
    {
        var kind = args.String("kind");
        var devices = new JsonArray();
        void Add(string name, string id) => devices.Add((JsonNode)new JsonObject { ["name"] = name, ["id"] = id });

        if (kind == EngineProtocol.DeviceKinds.Monitoring)
        {
            Add("Default", "default");
            foreach (var (name, id) in ObsRuntime.GetMonitoringDevices())
            {
                Add(name, id);
            }
        }
        else
        {
            var (type, property) = kind switch
            {
                EngineProtocol.DeviceKinds.Camera => ("dshow_input", "video_device_id"),
                EngineProtocol.DeviceKinds.Microphone => ("wasapi_input_capture", "device_id"),
                EngineProtocol.DeviceKinds.Speakers => ("wasapi_output_capture", "device_id"),
                EngineProtocol.DeviceKinds.Screen => ("monitor_capture", "monitor_id"),
                EngineProtocol.DeviceKinds.Window => ("window_capture", "window"),
                _ => throw new RequestFailure(EngineStatus.InvalidRequestField, "The field `kind` has an invalid value."),
            };

            foreach (var item in ObsRuntime.GetListItems(type, property))
            {
                if (item.Value.Length > 0 && !item.Disabled && item.Value != "DUMMY")
                {
                    Add(item.Name, item.Value);
                }
            }
        }

        return new JsonObject { ["kind"] = kind, ["devices"] = devices };
    }

    private JsonNode? SetMonitoringDevice(RequestArgs args)
    {
        var id = args.String("deviceId");
        var isDefault = string.Equals(id, "default", StringComparison.OrdinalIgnoreCase);
        var name = isDefault ? "Default" : args.OptionalString("deviceName") ?? id;
        if (isDefault)
        {
            id = "default";
        }

        if (!Obs.obs_set_audio_monitoring_device(name, id))
        {
            throw new RequestFailure(EngineStatus.ResourceActionFailed, "Stream Studio couldn't switch listening in to those headphones.");
        }

        Settings.SetMonitoringDevice(isDefault ? null : new MonitoringDevice(id, name));
        Settings.Save();
        return null;
    }

    private unsafe JsonNode? GetMonitoringDevice(RequestArgs args)
    {
        nint name = 0, id = 0;
        Obs.obs_get_audio_monitoring_device(&name, &id);
        return new JsonObject { ["deviceName"] = Utf8.ReadOrNull(name), ["deviceId"] = Utf8.ReadOrNull(id) };
    }
}
