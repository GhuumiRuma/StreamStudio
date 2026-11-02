using System.Text.Json;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Layouts;

public sealed class TikTokLayoutViewTests
{
    private const string Answer = """
        {
          "canvasWidth": 1080,
          "canvasHeight": 1920,
          "wholePicture": false,
          "items": [
            { "sceneItemId": 2, "sourceName": "Title", "sceneItemEnabled": true, "shown": false, "custom": true,
              "sceneItemTransform": { "positionX": 10, "positionY": 20, "scaleX": 2, "scaleY": 2, "sourceWidth": 400, "sourceHeight": 100 } },
            { "sceneItemId": 1, "sourceName": "Camera", "sceneItemEnabled": false, "shown": true, "custom": false,
              "sceneItemTransform": { "positionX": -656.25, "positionY": 0, "scaleX": 1.7777, "scaleY": 1.7777 } },
            "not an item",
            { "sourceName": "No number" },
            { "sceneItemId": 7, "sourceName": "Added just now" }
          ]
        }
        """;

    private static readonly ObsScene Main = new("Scene", 3,
    [
        new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 1, false, true, false, ObsTransform.Identity),
        new ObsSceneItem(2, "Title", "text_gdiplus_v3", ObsSourceKind.Text, 0, true, false, false, ObsTransform.Identity),
    ]);

    [Fact]
    public void ReadsTheEnginesAnswerTopFirst()
    {
        var view = Read(Answer, Main);

        Assert.Equal("Scene", view.SceneName);
        Assert.Equal(1080, view.Width);
        Assert.Equal(1920, view.Height);
        Assert.False(view.WholePicture);
        Assert.Equal("Scene", view.Scene.Name);
        Assert.Equal(3, view.Scene.Index);
        Assert.Equal(["Added just now", "Camera", "Title"], view.Scene.Items.Select(i => i.SourceName));

        var title = view.Scene.Items.Single(i => i.Id == 2);
        Assert.Equal(ObsSourceKind.Text, title.Kind);
        Assert.Equal("text_gdiplus_v3", title.InputKind);
        Assert.Equal(0, title.Index);
        Assert.False(title.Enabled);
        Assert.Equal(10, title.Transform.PositionX);
        Assert.Equal(2, title.Transform.ScaleY);
        Assert.Equal(400, title.Transform.SourceWidth);
        Assert.True(view.IsHidden(2));
        Assert.False(view.Follows(2));

        var camera = view.Scene.Items.Single(i => i.Id == 1);
        Assert.Equal(ObsSourceKind.Camera, camera.Kind);
        Assert.True(camera.Locked);
        Assert.Equal(1, camera.Index);
        Assert.False(camera.Enabled);
        Assert.Equal(-656.25, camera.Transform.PositionX);
        Assert.False(view.IsHidden(1));
        Assert.True(view.Follows(1));

        // Something the normal picture doesn't know about yet still shows, where the engine put it.
        var added = view.Scene.Items.Single(i => i.Id == 7);
        Assert.Equal(ObsSourceKind.Other, added.Kind);
        Assert.Null(added.InputKind);
        Assert.Equal(4, added.Index);
        Assert.True(added.Enabled);
        Assert.Equal(ObsTransform.Identity, added.Transform);
        Assert.True(view.Follows(7));
        Assert.Equal([2], view.Hidden);
        Assert.Equal(new HashSet<int> { 1, 7 }, view.Following);
    }

    [Theory]
    [InlineData("""{ "wholePicture": true }""", true)]
    [InlineData("""{ "canvasWidth": "wide", "items": "none" }""", false)]
    [InlineData("""[]""", false)]
    [InlineData("""null""", false)]
    public void MissingPartsFallBackToTikToksSize(string answer, bool wholePicture)
    {
        var view = Read(answer, null);

        Assert.Equal(ObsVerticalLayout.CanvasWidth, view.Width);
        Assert.Equal(ObsVerticalLayout.CanvasHeight, view.Height);
        Assert.Equal(wholePicture, view.WholePicture);
        Assert.Empty(view.Scene.Items);
        Assert.Equal(0, view.Scene.Index);
        Assert.Empty(view.Hidden);
        Assert.Empty(view.Following);
    }

    [Fact]
    public void SameAsComparesEverythingShown()
    {
        var view = Read(Answer, Main);

        Assert.True(view.SameAs(Read(Answer, Main)));
        Assert.False(view.SameAs(null));
        Assert.False(view.SameAs(view with { SceneName = "Other" }));
        Assert.False(view.SameAs(view with { WholePicture = true }));
        Assert.False(view.SameAs(view with { Hidden = new HashSet<int>() }));
        Assert.False(view.SameAs(view with { Following = new HashSet<int> { 1 } }));
        Assert.False(view.SameAs(Read(Answer.Replace("\"positionX\": 10", "\"positionX\": 11", StringComparison.Ordinal), Main)));
        Assert.False(view.SameAs(view with { ChatBoxes = new HashSet<int> { 2 } }));
    }

    [Fact]
    public void KnowsWhichItemsAreChatBoxesFromOtherSites()
    {
        var view = Read("""
            { "items": [
              { "sceneItemId": 3, "sourceName": "Chat box", "shown": false, "chat": true },
              { "sceneItemId": 4, "sourceName": "Alerts", "chat": false },
              { "sceneItemId": 5, "sourceName": "Odd", "chat": "yes" }
            ] }
            """, null);

        Assert.True(view.IsChatBox(3));
        Assert.True(view.IsHidden(3));
        Assert.False(view.IsChatBox(4));
        Assert.False(view.IsChatBox(5));
        Assert.Equal([3], view.ChatBoxes);
        Assert.Empty(Read(Answer, Main).ChatBoxes);
    }

    [Fact]
    public void ChangeSendsOnlyWhatItChanges()
    {
        var plain = new TikTokItemChange(5).ToJson();
        Assert.Equal(["sceneItemId"], plain.Select(p => p.Key));
        Assert.Equal(5, (int)plain["sceneItemId"]!);

        var full = new TikTokItemChange(6) { Reset = true, Shown = false, Transform = ObsTransform.Identity with { PositionX = 3 } }.ToJson();
        Assert.Equal(["sceneItemId", "reset", "shown", "sceneItemTransform"], full.Select(p => p.Key));
        Assert.True((bool)full["reset"]!);
        Assert.False((bool)full["shown"]!);
        Assert.Equal(3, (double)full["sceneItemTransform"]!["positionX"]!);

        var shown = new TikTokItemChange(7) { Shown = true }.ToJson();
        Assert.True((bool)shown["shown"]!);
        Assert.False(shown.ContainsKey("reset"));
    }

    private static TikTokLayoutView Read(string answer, ObsScene? main)
    {
        using var document = JsonDocument.Parse(answer);
        return TikTokLayoutView.FromJson("Scene", document.RootElement, main);
    }
}
