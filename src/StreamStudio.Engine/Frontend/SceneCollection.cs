using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Json;
using StreamStudio.Engine.Contracts.Secrets;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// Stream Studio's scenes inside libobs, doing the job OBS Studio's main window does for its scene list: the scenes in
/// her order, which one viewers see (program), which one she's preparing in "preview before viewers see it" mode, the
/// transition between them, and loading and saving the collection in OBS's own JSON format (the same format OBS 32
/// writes, so a saved collection also opens in OBS). Used only on the engine's main thread.
/// </summary>
internal sealed unsafe class SceneCollection : IDisposable
{
    public const string DefaultName = "Stream Studio";
    public const string DefaultSceneName = "Scene";
    public const string FadeName = "Fade";
    public const string CutName = "Cut";
    public const int DefaultTransitionMs = 300;
    public const int MinTransitionDurationMs = 50;
    public const int MaxTransitionDurationMs = 20_000;

    /// <summary>The global audio channels and the keys OBS saves them under.</summary>
    internal static readonly (uint Channel, string Key)[] AudioChannels =
    [
        (1, "DesktopAudioDevice1"),
        (2, "DesktopAudioDevice2"),
        (3, "AuxAudioDevice1"),
        (4, "AuxAudioDevice2"),
        (5, "AuxAudioDevice3"),
        (6, "AuxAudioDevice4"),
    ];

    /// <summary>Top-level keys this class reads and writes itself; every other key is kept as it was loaded.</summary>
    private static readonly HashSet<string> ManagedKeys = new(StringComparer.Ordinal)
    {
        "name", "sources", "groups", "scene_order", "current_scene", "current_program_scene", "current_transition",
        "transition_duration", "resolution", "version",
        "DesktopAudioDevice1", "DesktopAudioDevice2", "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4",
    };

    private static readonly string[] RelativePositionKeys = ["pos_rel", "scale_rel", "scale_ref", "bounds_rel"];

    private readonly List<nint> _scenes = [];
    private nint _fade;
    private nint _cut;
    private nint _transition;
    private int _transitionDurationMs = DefaultTransitionMs;
    private nint _program;
    private nint _preview;
    private JsonObject _extras = new();
    private string _transitionName = FadeName;
    private bool _disposed;

    public SceneCollection()
    {
        _fade = Obs.obs_source_create_private("fade_transition", FadeName, 0);
        _cut = Obs.obs_source_create_private("cut_transition", CutName, 0);
        SelectFallbackTransition();
        if (_transition == 0)
        {
            EngineLog.Current.Warn("Scenes", "No transitions are available, so scenes will switch without one.");
        }
    }

    /// <summary>Raised when scenes are added, removed, renamed or reordered.</summary>
    public event Action? SceneListChanged;

    /// <summary>Raised when another scene goes on the stream.</summary>
    public event Action<nint>? ProgramChanged;

    /// <summary>Raised when another scene is being prepared in studio mode (0 when studio mode ends).</summary>
    public event Action<nint>? PreviewChanged;

    public event Action<bool>? StudioModeChanged;

    public string Name { get; private set; } = DefaultName;

    /// <summary>The scenes, top of her list first. The collection owns one reference to each.</summary>
    public IReadOnlyList<nint> Scenes => _scenes;

    /// <summary>The scene viewers see, or 0 before anything is loaded.</summary>
    public nint Program => _program;

    /// <summary>The scene being prepared in studio mode; 0 outside studio mode.</summary>
    public nint Preview => _preview;

    /// <summary>The scene OBS calls "current": the one being prepared in studio mode, otherwise the one on the stream.</summary>
    public nint Current => StudioMode && _preview != 0 ? _preview : _program;

    public bool StudioMode { get; private set; }

    /// <summary>Whether item positions are kept in pixels (an older collection made for another canvas size).</summary>
    public bool Absolute { get; private set; }

    public int TransitionDurationMs
    {
        get => _transitionDurationMs;
        set => _transitionDurationMs = NormalizeTransitionDuration(value);
    }

    public string? TransitionName => _transition == 0 ? null : _transitionName;

    public string? TransitionUuid => _transition == 0 ? null : UuidOf(_transition);

    public string? TransitionKind => _transition == _cut && _cut != 0
        ? "cut_transition"
        : _transition == _fade && _fade != 0 ? "fade_transition" : null;

    /// <summary>Whether the last scene change was instant (a cut) rather than a fade, so a second picture can match it.</summary>
    public bool LastSwitchInstant { get; private set; } = true;

    public static string NameOf(nint source) => Utf8.Read(Obs.obs_source_get_name(source));

    public static string UuidOf(nint source) => Utf8.Read(Obs.obs_source_get_uuid(source));

    public bool Contains(nint scene) => scene != 0 && _scenes.Contains(scene);

    public int IndexOf(nint scene) => scene == 0 ? -1 : _scenes.IndexOf(scene);

    /// <summary>The scene with this name, or 0.</summary>
    public nint FindScene(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return 0;
        }

        foreach (var scene in _scenes)
        {
            if (string.Equals(NameOf(scene), name, StringComparison.Ordinal))
            {
                return scene;
            }
        }

        return 0;
    }

    /// <summary>
    /// Replaces everything with the collection in <paramref name="root"/> (OBS's JSON format). Raises no events: the
    /// caller announces the new collection once it's in place.
    /// </summary>
    public CollectionLoadSummary Load(JsonObject root, uint canvasWidth, uint canvasHeight, bool studioMode)
    {
        ArgumentNullException.ThrowIfNull(root);
        ObjectDisposedException.ThrowIf(_disposed, this);
        WebAddressSecrets.RevealCollection(root);
        WebAddressSecrets.RegisterPrivateUrls(root, EngineLog.Current.Masker.Register);
        Clear();

        Name = JsonRead.String(root, "name") is { Length: > 0 } name ? name : DefaultName;
        Absolute = UsesAbsoluteCoordinates(root, canvasWidth, canvasHeight);
        _extras = new JsonObject();
        foreach (var (key, value) in root)
        {
            if (!ManagedKeys.Contains(key) && !(Absolute && key == "migration_resolution"))
            {
                _extras[key] = value?.DeepClone();
            }
        }

        ObsRuntime.SetAbsoluteCoordinates(Absolute);
        using var data = ObsJson.ToData(root);
        foreach (var (channel, key) in AudioChannels)
        {
            using var device = new DataRef(Obs.obs_data_get_obj(data, key));
            if (device.IsNull)
            {
                continue;
            }

            var source = Obs.obs_load_source(device);
            if (source != 0)
            {
                Obs.obs_set_output_source(channel, source);
                Obs.obs_source_release(source);
            }
        }

        var state = new LoadState();
        using (var all = new ArrayRef(Obs.obs_data_array_create()))
        {
            using var sources = new ArrayRef(Obs.obs_data_get_array(data, "sources"));
            using var groups = new ArrayRef(Obs.obs_data_get_array(data, "groups"));
            if (!sources.IsNull)
            {
                Obs.obs_data_array_push_back_array(all, sources);
            }

            if (!groups.IsNull)
            {
                Obs.obs_data_array_push_back_array(all, groups);
            }

            var handle = GCHandle.Alloc(state);
            try
            {
                Obs.obs_load_sources(all, &OnSourceLoaded, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
        }

        _scenes.AddRange(OrderScenes(state.Scenes, ReadSceneOrder(root)));
        var createdDefault = false;
        if (_scenes.Count == 0)
        {
            AddSceneToList(DefaultSceneName, insertAt: 0);
            createdDefault = true;
        }

        var current = FindScene(JsonRead.String(root, "current_scene"));
        if (current == 0)
        {
            current = _scenes[0];
        }

        StudioMode = studioMode;
        if (studioMode)
        {
            var program = FindScene(JsonRead.String(root, "current_program_scene"));
            _program = program != 0 ? program : current;
            _preview = current;
        }
        else
        {
            _program = current;
            _preview = 0;
        }

        var transitionName = JsonRead.String(root, "current_transition");
        if (!TryGetTransition(transitionName, out var transition, out var canonicalName))
        {
            SelectFallbackTransition();
        }
        else
        {
            _transition = transition;
            _transitionName = canonicalName;
        }

        var duration = JsonRead.WholeLong(root, "transition_duration") ?? 0;
        TransitionDurationMs = duration is > 0 and <= int.MaxValue ? (int)duration : DefaultTransitionMs;

        Show(_program, force: true);
        return new CollectionLoadSummary(_scenes.Count, state.Inputs, Absolute, createdDefault);
    }

    /// <summary>
    /// Starts a new collection with one empty scene, like OBS's first run. With <paramref name="createAudioDefaults"/>,
    /// also adds "Desktop Audio" and "Mic/Aux" on the system's default devices (opening them).
    /// </summary>
    public void CreateDefault(bool createAudioDefaults)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        Name = DefaultName;
        Absolute = false;
        _extras = new JsonObject();
        SelectFallbackTransition();
        TransitionDurationMs = DefaultTransitionMs;
        StudioMode = false;
        ObsRuntime.SetAbsoluteCoordinates(false);

        if (createAudioDefaults)
        {
            CreateAudioDevice(1, "wasapi_output_capture", "Desktop Audio");
            CreateAudioDevice(3, "wasapi_input_capture", "Mic/Aux");
        }

        AddSceneToList(DefaultSceneName, insertAt: 0);
        _program = _scenes[0];
        Show(_program, force: true);
    }

    /// <summary>The collection as OBS would save it, as JSON text (written by libobs, so it reads back exactly).</summary>
    public string BuildSaveJson(uint canvasWidth, uint canvasHeight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var save = ObsJson.ToData(_extras);
        Obs.obs_data_set_string(save, "name", Name);

        var audio = new List<nint>();
        try
        {
            foreach (var (channel, key) in AudioChannels)
            {
                var source = Obs.obs_get_output_source(channel);
                if (source == 0)
                {
                    continue;
                }

                audio.Add(source);
                using var device = new DataRef(Obs.obs_save_source(source));
                Makeup.HoldBackAudio.Unapply(device.Handle);
                Obs.obs_data_set_obj(save, key, device);
            }

            var arrays = new SaveArrays(audio);
            var handle = GCHandle.Alloc(arrays);
            try
            {
                arrays.Sources = Obs.obs_save_sources_filtered(&KeepInSources, GCHandle.ToIntPtr(handle));
                Makeup.HoldBackAudio.UnapplyAll(arrays.Sources);
                arrays.Groups = Obs.obs_data_array_create();
                Obs.obs_enum_scenes(&SaveScene, GCHandle.ToIntPtr(handle));
                Obs.obs_data_set_array(save, "sources", arrays.Sources);
                Obs.obs_data_set_array(save, "groups", arrays.Groups);
            }
            finally
            {
                handle.Free();
                Obs.obs_data_array_release(arrays.Sources);
                Obs.obs_data_array_release(arrays.Groups);
            }
        }
        finally
        {
            foreach (var source in audio)
            {
                Obs.obs_source_release(source);
            }
        }

        using (var order = new ArrayRef(Obs.obs_data_array_create()))
        {
            foreach (var scene in _scenes)
            {
                using var entry = new DataRef(Obs.obs_data_create());
                Obs.obs_data_set_string(entry, "name", NameOf(scene));
                Obs.obs_data_array_push_back(order, entry);
            }

            Obs.obs_data_set_array(save, "scene_order", order);
        }

        if (Current != 0)
        {
            Obs.obs_data_set_string(save, "current_scene", NameOf(Current));
        }

        if (_program != 0)
        {
            Obs.obs_data_set_string(save, "current_program_scene", NameOf(_program));
        }

        Obs.obs_data_set_string(save, "current_transition", _transitionName);
        Obs.obs_data_set_int(save, "transition_duration", TransitionDurationMs);
        using (var resolution = new DataRef(Obs.obs_data_create()))
        {
            Obs.obs_data_set_int(resolution, "x", canvasWidth);
            Obs.obs_data_set_int(resolution, "y", canvasHeight);
            Obs.obs_data_set_obj(save, "resolution", resolution);
        }

        if (Absolute)
        {
            RemoveRelativePositionData(save);
        }

        Obs.obs_data_set_int(save, "version", Absolute ? 1 : 2);
        var json = Utf8.Read(Obs.obs_data_get_json_pretty(save));
        if (JsonNode.Parse(json) is JsonObject root)
        {
            return WebAddressSecrets.ProtectCollection(root).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        return json;
    }

    /// <summary>Puts a scene on the stream, with the transition unless <paramref name="force"/>.</summary>
    /// <returns>False when the scene isn't one of the collection's scenes.</returns>
    public bool SetProgram(nint scene, bool force = false)
    {
        if (!Contains(scene))
        {
            return false;
        }

        var changed = scene != _program;
        _program = scene;
        Show(scene, force);
        if (changed)
        {
            ProgramChanged?.Invoke(scene);
        }

        return true;
    }

    /// <summary>Chooses the scene being prepared in studio mode.</summary>
    /// <returns>False outside studio mode or when the scene isn't one of the collection's scenes.</returns>
    public bool SetPreview(nint scene)
    {
        if (!StudioMode || !Contains(scene))
        {
            return false;
        }

        if (scene != _preview)
        {
            _preview = scene;
            PreviewChanged?.Invoke(scene);
        }

        return true;
    }

    /// <summary>Turns "preview before viewers see it" on (preparing the scene that's live) or off.</summary>
    public void SetStudioMode(bool enabled)
    {
        if (enabled == StudioMode)
        {
            return;
        }

        StudioMode = enabled;
        _preview = enabled ? _program : 0;
        StudioModeChanged?.Invoke(enabled);
        if (enabled && _preview != 0)
        {
            PreviewChanged?.Invoke(_preview);
        }
    }

    /// <summary>In studio mode, sends the prepared scene to the stream and swaps the live one into preparation.</summary>
    /// <returns>False outside studio mode.</returns>
    public bool TriggerTransition()
    {
        if (!StudioMode)
        {
            return false;
        }

        var next = _preview;
        var previous = _program;
        if (next == 0)
        {
            return true;
        }

        SetProgram(next);
        if (previous != 0 && previous != next && Contains(previous))
        {
            _preview = previous;
            PreviewChanged?.Invoke(previous);
        }

        return true;
    }

    public bool SetTransition(string name)
    {
        if (!TryGetTransition(name, out var transition, out var canonicalName))
        {
            return false;
        }

        var changed = transition != _transition || !string.Equals(canonicalName, _transitionName, StringComparison.Ordinal);
        _transition = transition;
        _transitionName = canonicalName;
        if (changed && _program != 0)
        {
            Show(_program, force: true);
        }

        return true;
    }

    public JsonArray TransitionListJson()
    {
        var transitions = new JsonArray();
        if (_fade != 0)
        {
            transitions.Add((JsonNode)TransitionJson(_fade, FadeName, "fade_transition", fixedDuration: false));
        }

        if (_cut != 0)
        {
            transitions.Add((JsonNode)TransitionJson(_cut, CutName, "cut_transition", fixedDuration: true));
        }

        return transitions;
    }

    public JsonObject CurrentTransitionJson()
    {
        var fixedDuration = _transition != 0 && _transition == _cut;
        return CurrentTransitionJson(
            TransitionName,
            TransitionUuid,
            TransitionKind,
            fixedDuration,
            _transition == 0 ? null : TransitionDurationMs);
    }

    /// <summary>Creates a scene right below the current one, as OBS does.</summary>
    /// <returns>The scene, or 0 when libobs couldn't create it. The collection owns it.</returns>
    public nint AddScene(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var current = Current;
        var at = current != 0 ? _scenes.IndexOf(current) + 1 : _scenes.Count;
        var scene = AddSceneToList(name, at);
        if (scene == 0)
        {
            return 0;
        }

        if (_program == 0)
        {
            SetProgram(scene, force: true);
        }

        SceneListChanged?.Invoke();
        return scene;
    }

    /// <summary>Removes a scene. If it was on the stream or being prepared, the next scene takes its place.</summary>
    /// <returns>False when it isn't one of the collection's scenes or it's the last one.</returns>
    public bool RemoveScene(nint scene)
    {
        var index = IndexOf(scene);
        if (index < 0 || _scenes.Count < 2)
        {
            return false;
        }

        var replacement = _scenes[index + 1 < _scenes.Count ? index + 1 : index - 1];
        _scenes.RemoveAt(index);
        Obs.obs_source_remove(scene);
        if (scene == _program)
        {
            _program = replacement;
            Show(replacement, force: true);
            ProgramChanged?.Invoke(replacement);
        }

        if (scene == _preview)
        {
            _preview = replacement;
            PreviewChanged?.Invoke(replacement);
        }

        Obs.obs_source_release(scene);
        SceneListChanged?.Invoke();
        return true;
    }

    /// <summary>Moves a scene to another place in her list.</summary>
    public bool MoveScene(nint scene, int newIndex)
    {
        var index = IndexOf(scene);
        if (index < 0)
        {
            return false;
        }

        newIndex = Math.Clamp(newIndex, 0, _scenes.Count - 1);
        if (newIndex != index)
        {
            _scenes.RemoveAt(index);
            _scenes.Insert(newIndex, scene);
            SceneListChanged?.Invoke();
        }

        return true;
    }

    /// <summary>Tells listeners the list changed in a way the collection didn't make itself (a scene was renamed).</summary>
    public void NotifySceneListChanged() => SceneListChanged?.Invoke();

    /// <summary>The scene list as obs-websocket's GetSceneList reports it: bottom of the list first, index 0 at the bottom.</summary>
    public JsonArray SceneListJson()
    {
        var list = new JsonArray();
        var count = _scenes.Count;
        for (var i = count - 1; i >= 0; i--)
        {
            list.Add((JsonNode)new JsonObject
            {
                ["sceneName"] = NameOf(_scenes[i]),
                ["sceneUuid"] = UuidOf(_scenes[i]),
                ["sceneIndex"] = count - 1 - i,
            });
        }

        return list;
    }

    /// <summary>
    /// Removes every scene and source, like OBS does before loading another collection. Anything else holding a
    /// source (the preview, signal handlers) must let go first.
    /// </summary>
    public void Clear()
    {
        for (uint channel = 0; channel < ObsConst.MaxChannels; channel++)
        {
            Obs.obs_set_output_source(channel, 0);
        }

        if (_fade != 0)
        {
            Obs.obs_transition_set(_fade, 0);
        }

        if (_cut != 0)
        {
            Obs.obs_transition_set(_cut, 0);
        }

        _program = 0;
        _preview = 0;
        Obs.obs_enum_scenes(&RemoveSource, 0);
        Obs.obs_enum_sources(&RemoveSource, 0);
        foreach (var scene in _scenes)
        {
            Obs.obs_source_release(scene);
        }

        _scenes.Clear();
        while (Obs.obs_wait_for_destroy_queue())
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Clear();
        _disposed = true;
        if (_fade != 0)
        {
            Obs.obs_source_release(_fade);
            _fade = 0;
        }

        if (_cut != 0)
        {
            Obs.obs_source_release(_cut);
            _cut = 0;
        }

        _transition = 0;
    }

    /// <summary>
    /// The coordinate mode for a collection, as OBS 32 decides it, except that an older collection saved without a
    /// canvas size is read as made for the current canvas (the importer sets the canvas to her OBS's size first), so
    /// its layout keeps up when the canvas size changes later.
    /// </summary>
    internal static bool UsesAbsoluteCoordinates(JsonObject root, uint canvasWidth, uint canvasHeight)
    {
        var version = JsonRead.WholeLong(root, "version") ?? 0;
        if (version >= 2)
        {
            return false;
        }

        var resolution = root["resolution"] as JsonObject;
        var width = JsonRead.WholeLong(resolution, "x") ?? 0;
        var height = JsonRead.WholeLong(resolution, "y") ?? 0;
        return width > 0 && height > 0 && (width != canvasWidth || height != canvasHeight);
    }

    /// <summary>The names in "scene_order", top first.</summary>
    internal static List<string> ReadSceneOrder(JsonObject root)
    {
        var names = new List<string>();
        if (root["scene_order"] is JsonArray order)
        {
            foreach (var entry in order)
            {
                if (JsonRead.String(entry as JsonObject, "name") is { Length: > 0 } name)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    internal static int NormalizeTransitionDuration(int durationMs) =>
        Math.Clamp(durationMs, MinTransitionDurationMs, MaxTransitionDurationMs);

    internal static JsonObject CurrentTransitionJson(
        string? name,
        string? uuid,
        string? kind,
        bool fixedDuration,
        int? durationMs)
    {
        var transition = new JsonObject
        {
            ["transitionName"] = name,
            ["transitionUuid"] = uuid,
            ["transitionKind"] = kind,
            ["transitionFixed"] = fixedDuration,
            ["transitionConfigurable"] = false,
            ["transitionSettings"] = new JsonObject(),
        };
        transition["transitionDuration"] = fixedDuration ? null : durationMs;
        return transition;
    }

    internal static JsonObject TransitionJson(string name, string uuid, string kind, bool fixedDuration) => new()
    {
        ["transitionName"] = name,
        ["transitionUuid"] = uuid,
        ["transitionKind"] = kind,
        ["transitionFixed"] = fixedDuration,
        ["transitionConfigurable"] = false,
    };

    private static JsonObject TransitionJson(nint transition, string name, string kind, bool fixedDuration) =>
        TransitionJson(name, UuidOf(transition), kind, fixedDuration);

    private void SelectFallbackTransition()
    {
        if (_fade != 0)
        {
            _transition = _fade;
            _transitionName = FadeName;
        }
        else if (_cut != 0)
        {
            _transition = _cut;
            _transitionName = CutName;
        }
        else
        {
            _transition = 0;
            _transitionName = FadeName;
        }
    }

    private bool TryGetTransition(string? name, out nint transition, out string canonicalName)
    {
        if (string.Equals(name, FadeName, StringComparison.OrdinalIgnoreCase) && _fade != 0)
        {
            transition = _fade;
            canonicalName = FadeName;
            return true;
        }

        if (string.Equals(name, CutName, StringComparison.OrdinalIgnoreCase) && _cut != 0)
        {
            transition = _cut;
            canonicalName = CutName;
            return true;
        }

        transition = 0;
        canonicalName = string.Empty;
        return false;
    }

    /// <summary>Puts loaded scenes in the saved order; scenes the order doesn't mention follow in load order.</summary>
    internal static List<T> OrderScenes<T>(IReadOnlyList<T> loaded, IReadOnlyList<string> order, Func<T, string> nameOf)
    {
        var remaining = new List<T>(loaded);
        var ordered = new List<T>(loaded.Count);
        foreach (var name in order)
        {
            var index = remaining.FindIndex(scene => string.Equals(nameOf(scene), name, StringComparison.Ordinal));
            if (index >= 0)
            {
                ordered.Add(remaining[index]);
                remaining.RemoveAt(index);
            }
        }

        ordered.AddRange(remaining);
        return ordered;
    }

    private static List<nint> OrderScenes(List<nint> loaded, List<string> order) => OrderScenes(loaded, order, NameOf);

    private nint AddSceneToList(string name, int insertAt)
    {
        var scene = Obs.obs_scene_create(name);
        if (scene == 0)
        {
            return 0;
        }

        // The scene's reference is its source's reference, so the list owns it from here.
        var source = Obs.obs_scene_get_source(scene);
        _scenes.Insert(Math.Clamp(insertAt, 0, _scenes.Count), source);
        return source;
    }

    private void Show(nint scene, bool force)
    {
        LastSwitchInstant = force || _transition == 0 || _transition == _cut || TransitionDurationMs <= 0 || scene == 0;
        if (_transition == 0)
        {
            Obs.obs_set_output_source(0, scene);
            return;
        }

        var attached = Obs.obs_get_output_source(0);
        if (attached != _transition)
        {
            Obs.obs_set_output_source(0, _transition);
        }

        if (attached != 0)
        {
            Obs.obs_source_release(attached);
        }

        if (force || _transition == _cut || TransitionDurationMs <= 0 || scene == 0)
        {
            Obs.obs_transition_set(_transition, scene);
        }
        else
        {
            // False only when that scene is already showing and nothing is moving, which is fine.
            Obs.obs_transition_start(_transition, ObsTransitionMode.Auto, (uint)TransitionDurationMs, scene);
        }
    }

    private static void CreateAudioDevice(uint channel, string kind, string name)
    {
        using var settings = new DataRef(Obs.obs_data_create());
        Obs.obs_data_set_string(settings, "device_id", "default");
        var source = Obs.obs_source_create(kind, name, settings, 0);
        if (source == 0)
        {
            EngineLog.Current.Warn("Scenes", $"Couldn't add {name}.");
            return;
        }

        Obs.obs_set_output_source(channel, source);
        Obs.obs_source_release(source);
    }

    private static void RemoveRelativePositionData(nint save)
    {
        foreach (var arrayKey in (ReadOnlySpan<string>)["sources", "groups"])
        {
            using var array = new ArrayRef(Obs.obs_data_get_array(save, arrayKey));
            if (array.IsNull)
            {
                continue;
            }

            var count = Obs.obs_data_array_count(array);
            for (nuint i = 0; i < count; i++)
            {
                using var source = new DataRef(Obs.obs_data_array_item(array, i));
                if (ObsJson.GetString(source, "id") is not ("scene" or "group"))
                {
                    continue;
                }

                using var settings = new DataRef(Obs.obs_data_get_obj(source, "settings"));
                using var items = new ArrayRef(settings.IsNull ? 0 : Obs.obs_data_get_array(settings, "items"));
                if (items.IsNull)
                {
                    continue;
                }

                var itemCount = Obs.obs_data_array_count(items);
                for (nuint j = 0; j < itemCount; j++)
                {
                    using var item = new DataRef(Obs.obs_data_array_item(items, j));
                    foreach (var key in RelativePositionKeys)
                    {
                        Obs.obs_data_erase(item, key);
                    }
                }
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnSourceLoaded(nint state, nint source)
    {
        try
        {
            var load = (LoadState)GCHandle.FromIntPtr(state).Target!;
            if (Obs.obs_source_is_scene(source))
            {
                // obs_load_sources lets go of what it loaded, so a scene nothing else uses needs a reference to stay.
                var scene = Obs.obs_source_get_ref(source);
                if (scene != 0)
                {
                    load.Scenes.Add(scene);
                }
            }
            else if (Obs.obs_source_get_type(source) == ObsSourceType.Input)
            {
                load.Inputs++;
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("Scenes", "Couldn't keep a loaded scene.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte KeepInSources(nint state, nint source)
    {
        try
        {
            if (Obs.obs_source_is_group(source) || Obs.obs_source_is_scene(source))
            {
                return 0;
            }

            var save = (SaveArrays)GCHandle.FromIntPtr(state).Target!;
            return save.Audio.Contains(source) ? (byte)0 : (byte)1;
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("Scenes", "Couldn't save a source.", ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte SaveScene(nint state, nint source)
    {
        try
        {
            var save = (SaveArrays)GCHandle.FromIntPtr(state).Target!;
            var data = Obs.obs_save_source(source);
            Obs.obs_data_array_push_back(Obs.obs_source_is_scene(source) ? save.Sources : save.Groups, data);
            Obs.obs_data_release(data);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("Scenes", "Couldn't save a scene.", ex);
        }

        return 1;
    }

    [UnmanagedCallersOnly]
    private static byte RemoveSource(nint param, nint source)
    {
        Obs.obs_source_remove(source);
        return 1;
    }

    private sealed class LoadState
    {
        public List<nint> Scenes { get; } = [];

        public int Inputs { get; set; }
    }

    private sealed class SaveArrays(List<nint> audio)
    {
        public List<nint> Audio { get; } = audio;

        public nint Sources { get; set; }

        public nint Groups { get; set; }
    }
}

/// <summary>What a collection load found.</summary>
/// <param name="Scenes">How many scenes there are now.</param>
/// <param name="Inputs">How many sources (cameras, pictures, browser pages…) were loaded.</param>
/// <param name="Absolute">Whether positions are kept in pixels because the collection was made for another canvas size.</param>
/// <param name="CreatedDefaultScene">Whether the collection had no scenes, so an empty "Scene" was added.</param>
internal readonly record struct CollectionLoadSummary(int Scenes, int Inputs, bool Absolute, bool CreatedDefaultScene);
