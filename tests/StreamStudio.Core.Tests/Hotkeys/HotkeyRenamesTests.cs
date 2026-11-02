using System.Text.Json;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Hotkeys;

public sealed class HotkeyRenamesTests
{
    [Theory]
    [InlineData("SceneNameChanged", """{"sceneUuid":"u1","oldSceneName":"Old","sceneName":"New"}""", HotkeyRenameKind.Scene)]
    [InlineData("InputNameChanged", """{"inputUuid":"u2","oldInputName":"Old","inputName":"New"}""", HotkeyRenameKind.Source)]
    public void ReadsRenamesFromObsAndEngineEvents(string type, string data, HotkeyRenameKind kind) =>
        Assert.Equal(new HotkeyRename(kind, "Old", "New"), HotkeyRenames.FromEvent(Event(type, data)));

    [Theory]
    [InlineData("CurrentProgramSceneChanged", """{"sceneName":"New"}""")]
    [InlineData("SceneNameChanged", """{"sceneName":"New"}""")]
    [InlineData("SceneNameChanged", """{"oldSceneName":"","sceneName":"New"}""")]
    [InlineData("SceneNameChanged", """{"oldSceneName":"Old","sceneName":null}""")]
    [InlineData("InputNameChanged", """{"oldInputName":"Same","inputName":"Same"}""")]
    [InlineData("InputNameChanged", """{"oldInputName":1,"inputName":"New"}""")]
    [InlineData("InputNameChanged", "[]")]
    [InlineData("SceneNameChanged", "null")]
    public void IgnoresOtherEventsAndIncompleteRenames(string type, string data) =>
        Assert.Null(HotkeyRenames.FromEvent(Event(type, data)));

    [Fact]
    public void RenamingASceneMovesItsShortcutsWhereverItIsUsed()
    {
        var hotkeys = new HotkeySettings
        {
            Scenes = Map(("Old", "F13"), ("Other", "F14")),
            Sources = new(StringComparer.Ordinal)
            {
                ["Old"] = Map(("Camera", "F15")),
                // The renamed scene sits inside another scene, where it's shown and hidden like a source.
                ["Other"] = Map(("Old", "F16"), ("Camera", "F17")),
            },
        };
        var rename = new HotkeyRename(HotkeyRenameKind.Scene, "Old", "New");

        Assert.True(HotkeyRenames.Affects(hotkeys, rename));
        HotkeyRenames.Apply(hotkeys, rename);

        Assert.Equal(Map(("New", "F13"), ("Other", "F14")), hotkeys.Scenes);
        Assert.Equal(["New", "Other"], hotkeys.Sources.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Map(("Camera", "F15")), hotkeys.Sources["New"]);
        Assert.Equal(Map(("New", "F16"), ("Camera", "F17")), hotkeys.Sources["Other"]);
    }

    [Fact]
    public void RenamingASourceMovesItsShortcutInEveryScene()
    {
        var hotkeys = new HotkeySettings
        {
            Sources = new(StringComparer.Ordinal)
            {
                ["A"] = Map(("Cam", "F15"), ("Mic", "F16")),
                ["B"] = Map(("Cam", "F17")),
                ["C"] = Map(("Mic", "F18")),
            },
        };
        var rename = new HotkeyRename(HotkeyRenameKind.Source, "Cam", "Camera");

        Assert.True(HotkeyRenames.Affects(hotkeys, rename));
        HotkeyRenames.Apply(hotkeys, rename);

        Assert.Equal(Map(("Camera", "F15"), ("Mic", "F16")), hotkeys.Sources["A"]);
        Assert.Equal(Map(("Camera", "F17")), hotkeys.Sources["B"]);
        Assert.Equal(Map(("Mic", "F18")), hotkeys.Sources["C"]);
    }

    [Fact]
    public void TheRenamedOneReplacesAShortcutLeftBehindUnderItsNewName()
    {
        var hotkeys = new HotkeySettings { Scenes = Map(("Old", "F13"), ("New", "F20")) };

        HotkeyRenames.Apply(hotkeys, new HotkeyRename(HotkeyRenameKind.Scene, "Old", "New"));

        Assert.Equal(Map(("New", "F13")), hotkeys.Scenes);
    }

    [Fact]
    public void RenamesOfThingsWithoutShortcutsChangeNothing()
    {
        var hotkeys = new HotkeySettings
        {
            Scenes = Map(("A", "F13")),
            Sources = new(StringComparer.Ordinal) { ["A"] = Map(("Cam", "F14")) },
        };

        Assert.False(HotkeyRenames.Affects(hotkeys, new HotkeyRename(HotkeyRenameKind.Scene, "B", "C")));
        Assert.False(HotkeyRenames.Affects(hotkeys, new HotkeyRename(HotkeyRenameKind.Source, "Mic", "Microphone")));
        // A source rename only looks inside scenes: the scene list itself is about scenes.
        Assert.False(HotkeyRenames.Affects(hotkeys, new HotkeyRename(HotkeyRenameKind.Source, "A", "Z")));
    }

    private static Dictionary<string, string> Map(params (string Name, string Keys)[] entries) =>
        entries.ToDictionary(e => e.Name, e => e.Keys, StringComparer.Ordinal);

    private static ObsEvent Event(string type, string data)
    {
        using var document = JsonDocument.Parse(data);
        return new ObsEvent(type, document.RootElement.Clone());
    }
}
