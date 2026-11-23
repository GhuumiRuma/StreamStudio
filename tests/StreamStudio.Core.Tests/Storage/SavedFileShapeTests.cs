using System.Text.Json;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

/// <summary>
/// Guard rails for what is written to disk: property and enum names are the file format, so renaming one silently loses
/// what people saved. Each test reads a file written by an earlier version, and checks the names that must stay.
/// </summary>
public class SavedFileShapeTests
{
    private static HashSet<string> Names(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Settings_keep_their_top_level_names_and_survive_a_round_trip()
    {
        var json = JsonSerializer.Serialize(new AppSettings(), StudioJson.File);
        using var document = JsonDocument.Parse(json);
        var names = Names(document.RootElement);

        foreach (var expected in new[]
        {
            "schemaVersion", "firstRunCompleted", "theme", "startWithWindows", "closeWindow", "videoEngine", "builtInEngine", "relay",
            "streamRecording", "destinations", "overlay", "twitch", "obs", "tools", "hotkeys", "editor", "chatPanel", "chatWindow",
            "soundboardWindow", "cameraWindow",
        })
        {
            Assert.Contains(expected, names);
        }

        var again = JsonSerializer.Serialize(JsonSerializer.Deserialize<AppSettings>(json, StudioJson.File), StudioJson.File);
        Assert.Equal(json, again);
    }

    [Fact]
    public void Settings_written_by_an_older_version_are_read_with_defaults_for_what_is_missing()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"schemaVersion":1,"theme":"dark","closeToTray":false}""", StudioJson.File)!;

        Assert.Equal(ThemePreference.Dark, settings.Theme);
        Assert.False(settings.CloseToTray);
        Assert.NotEmpty(settings.Destinations);
    }

    [Fact]
    public void The_studio_file_keeps_its_top_level_names_and_survives_a_round_trip()
    {
        var json = JsonSerializer.Serialize(StudioState.CreateDefault(), StudioJson.File);
        using var document = JsonDocument.Parse(json);
        var names = Names(document.RootElement);

        foreach (var expected in new[]
        {
            "schemaVersion", "soundboards", "soundsOnStream", "masterVolume", "stickers", "stickerGroups", "goals", "timers", "texts",
            "socials", "screens", "activeScreenId", "chat", "alerts",
        })
        {
            Assert.Contains(expected, names);
        }

        var again = JsonSerializer.Serialize(JsonSerializer.Deserialize<StudioState>(json, StudioJson.File), StudioJson.File);
        Assert.Equal(json, again);
    }

    [Fact]
    public void A_studio_file_with_a_soundboard_keeps_its_sounds()
    {
        var state = JsonSerializer.Deserialize<StudioState>(
            """{"schemaVersion":1,"soundsOnStream":false,"masterVolume":0.5,"soundboards":[{"id":"b1","name":"Main","sounds":[{"id":"s1","name":"Ding","mediaId":"0123456789abcdef0123456789abcdef.mp3","volume":0.8}]}]}""",
            StudioJson.File)!;

        Assert.False(state.SoundsOnStream);
        var sound = Assert.Single(Assert.Single(state.Soundboards).Sounds);
        Assert.Equal("0123456789abcdef0123456789abcdef.mp3", sound.MediaId);
        Assert.Equal(0.8, sound.Volume);
    }

    [Fact]
    public void Layouts_keep_their_names_and_enum_words()
    {
        var item = new SavedLayoutItem { SourceName = "Camera", Kind = ObsSourceKind.Other, Fit = ObsFitMode.Free, Width = 10, Height = 5 };
        var state = new LayoutLibraryState { Layouts = [new SavedLayout { Id = "l1", Name = "Corner", Items = [item] }] };

        var json = JsonSerializer.Serialize(state, StudioJson.File);
        using var document = JsonDocument.Parse(json);
        var layout = document.RootElement.GetProperty("layouts")[0];

        Assert.Equal(["canvasHeight", "canvasWidth", "id", "items", "name", "savedAt"], Names(layout).Order().ToArray());
        var savedItem = layout.GetProperty("items")[0];
        foreach (var expected in new[] { "sourceName", "kind", "x", "y", "width", "height", "rotation", "flipHorizontally", "flipVertically", "fit", "boxAlignment", "cropLeft", "cropTop", "cropRight", "cropBottom" })
        {
            Assert.Contains(expected, Names(savedItem));
        }

        Assert.Equal("free", savedItem.GetProperty("fit").GetString());
        var back = JsonSerializer.Deserialize<LayoutLibraryState>(json, StudioJson.File)!;
        Assert.Equal("Corner", Assert.Single(back.Layouts).Name);
        Assert.Equal(10, back.Layouts[0].Items[0].Width);
    }

    [Fact]
    public void Face_looks_keep_the_look_as_an_object_and_read_back_the_same()
    {
        var state = new FaceLookLibraryState { Looks = [new SavedFaceLook { Id = "f1", Name = "Soft", LookJson = """{"name":"Soft"}""" }] };

        var json = JsonSerializer.Serialize(state, StudioJson.File);
        using var document = JsonDocument.Parse(json);
        var look = document.RootElement.GetProperty("looks")[0];

        Assert.Equal(["id", "look", "name", "savedAt"], Names(look).Order().ToArray());
        Assert.Equal(JsonValueKind.Object, look.GetProperty("look").ValueKind);
        var back = JsonSerializer.Deserialize<FaceLookLibraryState>(json, StudioJson.File)!;
        Assert.Contains("Soft", Assert.Single(back.Looks).LookJson);
    }

    [Fact]
    public void The_recordings_list_keeps_its_names_and_tolerates_missing_parts()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(
            new RecordingIndexFile { Recordings = [new RecordingIndexEntry { Id = "a", Name = "n", SavedAt = "t", Format = "wav", Source = "s", Hash = "h", DurationMs = 5 }] },
            options);
        using var document = JsonDocument.Parse(json);

        Assert.Equal(["recordings", "schemaVersion"], Names(document.RootElement).Order().ToArray());
        Assert.Equal(["durationMs", "format", "hash", "id", "name", "savedAt", "source"], Names(document.RootElement.GetProperty("recordings")[0]).Order().ToArray());
        var sparse = JsonSerializer.Deserialize<RecordingIndexFile>("""{"recordings":[null,{"id":"a"}]}""", options)!;
        Assert.Equal(2, sparse.Recordings!.Count);
    }
}
