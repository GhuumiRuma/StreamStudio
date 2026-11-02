using System.Text.Json.Nodes;
using StreamStudio.Core.Engine.Import.Reimport;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Secrets;
using ChangeKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChangeKind;
using ChoiceKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChoiceKind;

namespace StreamStudio.Core.Tests.Engine.Import.Reimport;

public sealed class SceneImportComparerTests
{
    private const string Depstech = "Depstech webcam:fake-usb-0001";
    private const string CaptureCard = "AVerMedia HD Capture GC573 1:fake-pci-0002";
    private const string FakeMic = "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}";
    private static readonly string AlertBoxUrl = "https://streamlabs.com/alert-box/v3/" + StreamlabsWidgetFixtures.FakeToken;
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly SceneImportOrigin Obs = new(SceneImportOriginKind.Obs, @"C:\FakeObs\basic\scenes\Untitled.json", "Untitled");
    private static readonly SceneImportOrigin Streamlabs = new(SceneImportOriginKind.Streamlabs, "fake-collection", "Main");

    [Fact]
    public void IdenticalCollectionHasNothingToDo()
    {
        var current = Collection(Scene("Just Chatting"), Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "one" }));
        var plan = Compare(current, current);

        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void ScenesTheEngineSavedAgainAreNotChanges()
    {
        // What OBS wrote, and the same scenes after the engine loaded and saved them: uuids, every default written out,
        // Stream Studio's own ss_* notes, what DirectShow remembers, and 60 written as 60.0.
        var fromObs = Parse("""
            {
              "name": "Untitled",
              "current_scene": "Gaming",
              "scene_order": [ { "name": "Gaming" } ],
              "sources": [
                { "name": "Gaming", "id": "scene", "settings": { "items": [
                  { "name": "Webcam", "visible": true, "pos": { "x": 10, "y": 20 }, "scale": { "x": 0.3333333333, "y": 0.5 } } ] } },
                { "name": "Webcam", "id": "dshow_input",
                  "settings": { "video_device_id": "Depstech webcam:fake-usb-0001", "res_type": 1, "resolution": "1920x1080", "fps": 60 },
                  "filters": [ { "name": "Green screen", "id": "chroma_key_filter_v2", "settings": { "similarity": 400 } } ] }
              ]
            }
            """);
        var savedByEngine = Parse("""
            {
              "name": "Untitled",
              "current_scene": "Gaming",
              "current_program_scene": "Gaming",
              "scene_order": [ { "name": "Gaming" } ],
              "sources": [
                { "name": "Gaming", "uuid": "0d4c5a3e-0000-4000-8000-000000000001", "id": "scene", "versioned_id": "scene",
                  "settings": { "id_counter": 1, "custom_size": false, "items": [
                    { "name": "Webcam", "source_uuid": "0d4c5a3e-0000-4000-8000-000000000002", "visible": true, "locked": false,
                      "rot": 0.0, "align": 5, "bounds_type": 0, "bounds_align": 0, "bounds_crop": false,
                      "crop_left": 0, "crop_top": 0, "crop_right": 0, "crop_bottom": 0, "id": 1, "group_item_backup": false,
                      "pos": { "x": 10.0, "y": 20.0 }, "scale": { "x": 0.3333333432674408, "y": 0.5 }, "bounds": { "x": 0.0, "y": 0.0 },
                      "scale_filter": "disable", "blend_method": "default", "blend_type": "normal", "private_settings": {} } ] },
                  "mixers": 0, "sync": 0, "flags": 0, "volume": 1.0, "balance": 0.5, "enabled": true, "muted": false,
                  "deinterlace_mode": 0, "deinterlace_field_order": 0, "monitoring_type": 0, "private_settings": {} },
                { "name": "Webcam", "uuid": "0d4c5a3e-0000-4000-8000-000000000002", "id": "dshow_input", "versioned_id": "dshow_input",
                  "settings": { "video_device_id": "Depstech webcam:fake-usb-0001", "res_type": 1, "resolution": "1920x1080", "fps": 60.0,
                    "active": true, "last_video_device_id": "Depstech webcam:fake-usb-0001", "last_resolution": "1920x1080", "ss_label": "Webcam" },
                  "filters": [ { "name": "Green screen", "uuid": "0d4c5a3e-0000-4000-8000-000000000003", "id": "chroma_key_filter",
                    "versioned_id": "chroma_key_filter_v2", "enabled": true, "settings": { "similarity": 400 }, "mixers": 0, "private_settings": {} } ],
                  "mixers": 255, "sync": 0, "flags": 0, "volume": 1.0, "balance": 0.5, "enabled": true, "muted": false,
                  "deinterlace_mode": 0, "deinterlace_field_order": 0, "monitoring_type": 0, "private_settings": {} }
              ]
            }
            """);

        Assert.Empty(Compare(savedByEngine, fromObs).Changes);
    }

    [Fact]
    public void NewSceneIsSafeToBringOver()
    {
        var current = Collection(Scene("Just Chatting"));
        var incoming = Collection(Scene("Just Chatting"), Scene("Gaming"));

        var change = Assert.Single(Compare(current, incoming).Changes, c => c.Kind == ChangeKind.NewScene);

        Assert.Equal("Gaming", change.Name);
        Assert.False(change.IsConflict);
        Assert.Equal(ChoiceKind.UseTheirs, change.DefaultChoice);
        Assert.Contains("New scene", change.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void SameNamedSceneWithoutLedgerIsAConflict()
    {
        var current = Collection(Scene("Gaming", Item("Camera")));
        var incoming = Collection(Scene("Gaming", Item("Camera"), Item("Chat")));

        var change = Assert.Single(Compare(current, incoming).Changes, c => c.Name == "Gaming");

        Assert.Equal(ChangeKind.Conflict, change.Kind);
        Assert.True(change.IsConflict);
        Assert.Equal(ChoiceKind.KeepMine, change.DefaultChoice);
    }

    [Fact]
    public void LedgerSeparatesChangedThereOnlyFromChangedInBothPlaces()
    {
        var saved = Collection(Scene("Gaming", Item("Camera")));
        var incoming = Collection(Scene("Gaming", Item("Camera"), Item("Chat")));
        var ledger = LedgerAfter(saved, saved);

        var safe = Assert.Single(Compare(saved, incoming, ledger).Changes, c => c.Name == "Gaming");
        Assert.Equal(ChangeKind.ChangedScene, safe.Kind);
        Assert.False(safe.IsConflict);
        Assert.Equal(ChoiceKind.UseTheirs, safe.DefaultChoice);

        var mineChangedToo = Collection(Scene("Gaming", Item("Camera"), Item("Overlay")));
        var conflict = Assert.Single(Compare(mineChangedToo, incoming, ledger).Changes, c => c.Name == "Gaming");
        Assert.Equal(ChangeKind.Conflict, conflict.Kind);
        Assert.Equal(ChoiceKind.KeepMine, conflict.DefaultChoice);
    }

    [Fact]
    public void ChangesMadeOnlyInStreamStudioAreLeftAlone()
    {
        var fromObs = Collection(Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1280x720"));
        var ledger = LedgerAfter(fromObs, fromObs);
        var mine = Clone(fromObs);
        ItemsOf(Named(mine, "Gaming"))[0]!["pos"] = Vec(640, 360);
        Named(mine, "Webcam")["settings"]!["resolution"] = "1920x1080";

        Assert.Empty(Compare(mine, fromObs, ledger).Changes);
    }

    [Fact]
    public void AChangeMadeOnlyInObsIsSafeToUpdateAndKeepsHerCopysIdentity()
    {
        const string HerUuid = "aaaaaaaa-0000-4000-8000-000000000001";
        var before = Collection(Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1280x720"));
        var mine = Clone(before);
        Named(mine, "Webcam")["uuid"] = HerUuid;
        var ledger = LedgerAfter(before, mine);
        var after = Clone(before);
        Named(after, "Webcam")["settings"]!["resolution"] = "1920x1080";

        var plan = Compare(mine, after, ledger);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("source:Webcam", change.Id);
        Assert.Equal(ChangeKind.ChangedSource, change.Kind);
        Assert.Equal("“Webcam” changed in OBS", change.Title);
        Assert.False(change.IsConflict);
        Assert.Equal(ChoiceKind.UseTheirs, change.DefaultChoice);

        var result = Apply(mine, plan);
        Assert.Equal("1920x1080", (string?)Named(result, "Webcam")["settings"]!["resolution"]);
        Assert.Equal(HerUuid, (string?)Named(result, "Webcam")["uuid"]);
        Assert.Empty(Compare(result, after, LedgerAfter(after, result)).Changes);
    }

    [Fact]
    public void ChangesOnBothSidesAreAskedAboutAndKeepHersByDefault()
    {
        var before = Collection(Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1280x720"));
        var ledger = LedgerAfter(before, before);
        var mine = Clone(before);
        Named(mine, "Webcam")["settings"]!["fps"] = 30;
        var theirs = Clone(before);
        Named(theirs, "Webcam")["settings"]!["resolution"] = "1920x1080";

        var plan = Compare(mine, theirs, ledger);

        var change = Assert.Single(plan.Changes);
        Assert.Equal(ChangeKind.Conflict, change.Kind);
        Assert.Equal("“Webcam” changed in both apps", change.Title);
        Assert.True(change.IsConflict);
        Assert.Equal(ChoiceKind.KeepMine, change.DefaultChoice);
        Assert.DoesNotContain(change.Choices, c => c.Kind == ChoiceKind.KeepBoth);
        Assert.True(JsonNode.DeepEquals(mine, Apply(mine, plan)));
    }

    [Fact]
    public void AfterKeepingHersOnlyANewChangeInObsIsAskedAbout()
    {
        var fromObs = Collection(Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1280x720"));
        var mine = Collection(Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1920x1080"));
        var ledger = LedgerAfter(fromObs, mine);

        Assert.Empty(Compare(mine, fromObs, ledger).Changes);

        var changedAgain = Clone(fromObs);
        Named(changedAgain, "Webcam")["settings"]!["resolution"] = "2560x1440";
        var change = Assert.Single(Compare(mine, changedAgain, ledger).Changes);
        Assert.Equal("“Webcam” changed in OBS again", change.Title);
        Assert.Equal(ChoiceKind.KeepMine, change.DefaultChoice);
    }

    [Fact]
    public void RemovedThereDefaultsToKeepingMine()
    {
        var saved = Collection(Scene("Browser"));
        var incoming = Collection();
        var ledger = LedgerAfter(saved, saved);

        var change = Assert.Single(Compare(saved, incoming, ledger).Changes);

        Assert.Equal(ChangeKind.RemovedScene, change.Kind);
        Assert.Equal(ChoiceKind.KeepMine, change.DefaultChoice);
    }

    [Fact]
    public void ScenesCopiedBeforeStreamStudioKeptTrackAreAskedAboutWhenTheyreGoneFromObs()
    {
        var mine = Collection(Scene("Just Chatting", Item("Chat")), Scene("Browser", Item("Alerts")));
        mine["scene_order"] = Order("Just Chatting", "Browser");
        mine["current_scene"] = "Browser";
        var incoming = Collection(Scene("Just Chatting", Item("Chat")), Scene("Gaming", Item("Game Capture")), GameCapture());

        Assert.DoesNotContain(Compare(mine, incoming).Changes, c => c.Kind == ChangeKind.RemovedScene);

        var plan = Compare(mine, incoming, legacy: true);
        var removed = Assert.Single(plan.Changes, c => c.Kind == ChangeKind.RemovedScene);
        Assert.Equal("removed-scene:Browser", removed.Id);
        Assert.Equal("“Browser” isn't in OBS", removed.Title);
        Assert.Contains("If you made it in Stream Studio, keep it.", removed.Summary, StringComparison.Ordinal);
        Assert.Equal(ChoiceKind.KeepMine, removed.DefaultChoice);

        var result = Apply(mine, plan, Defaults(plan, ("removed-scene:Browser", ChoiceKind.RemoveMine)));
        Assert.DoesNotContain(Sources(result), s => (string?)s["name"] == "Browser");
        Assert.Equal(["Just Chatting", "Gaming"], OrderOf(result));
        Assert.Equal("Just Chatting", (string?)result["current_scene"]);
    }

    [Fact]
    public void HerLastSceneIsNeverRemoved()
    {
        var mine = Collection(Scene("Browser", Item("Alerts")));
        var incoming = Collection(Scene("Gaming", Item("Game Capture")), GameCapture());
        var plan = Compare(mine, incoming, legacy: true);

        var result = Apply(mine, plan, Defaults(plan, ("new-scene:Gaming", ChoiceKind.KeepMine), ("removed-scene:Browser", ChoiceKind.RemoveMine)));

        Assert.Contains(Sources(result), s => (string?)s["name"] == "Browser");
    }

    [Fact]
    public void SameContentsWithNewNameLooksLikeRename()
    {
        var current = Collection(Scene("Browser", Item("Camera")));
        var incoming = Collection(Scene("Gaming", Item("Camera")));

        var change = Assert.Single(Compare(current, incoming).Changes, c => c.Kind == ChangeKind.RenamedScene);

        Assert.Equal(ChoiceKind.KeepMine, change.DefaultChoice);
        Assert.Contains("may now be called", change.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingHerSceneToMatchObsKeepsItsPlaceAndIsntAlsoListedAsRemoved()
    {
        var mine = Collection(Scene("Just Chatting", Item("Chat")), Scene("Browser", Item("Webcam")), Webcam(Depstech, "1920x1080"));
        mine["scene_order"] = Order("Browser", "Just Chatting");
        mine["current_scene"] = "Browser";
        mine["current_program_scene"] = "Browser";
        var incoming = Collection(Scene("Just Chatting", Item("Chat")), Scene("Gaming", Item("Webcam")), Webcam(Depstech, "1920x1080"));

        var plan = Compare(mine, incoming, legacy: true);

        var rename = Assert.Single(plan.Changes);
        Assert.Equal(ChangeKind.RenamedScene, rename.Kind);
        Assert.Equal("Browser", rename.MyName);
        Assert.Equal("“Browser” may now be called “Gaming” in OBS", rename.Title);

        var result = Apply(mine, plan, Defaults(plan, (rename.Id, ChoiceKind.RenameMine)));
        Assert.DoesNotContain(Sources(result), s => (string?)s["name"] == "Browser");
        Assert.Equal(["Gaming", "Just Chatting"], OrderOf(result));
        Assert.Equal("Gaming", (string?)result["current_scene"]);
        Assert.Equal("Gaming", (string?)result["current_program_scene"]);
    }

    [Fact]
    public void StreamStudioMadeSameNamedSourceDefaultsToKeepBoth()
    {
        var current = Collection(Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "mine" }));
        var incoming = Collection(Scene("Gaming", Item("Camera")), Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "theirs" }));

        var change = Assert.Single(Compare(current, incoming).Changes, c => c.Id == "source:Camera");

        Assert.Equal(ChoiceKind.KeepBoth, change.DefaultChoice);
        Assert.Contains("keep both", change.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("“Camera (OBS)”", change.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void ChoicesCreateResultingCollectionWithoutOverwritingUnasked()
    {
        var current = Collection(Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "mine" }));
        var incoming = Collection(Scene("Gaming", Item("Camera")), Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "theirs" }));
        var plan = Compare(current, incoming);

        var result = Apply(current, plan);

        Assert.Contains("Camera", Names(result));
        Assert.Contains("Camera (OBS)", Names(result));
        Assert.Equal("mine", (string?)Named(result, "Camera")["settings"]!["video_device_id"]);
        Assert.Equal(["Camera (OBS)"], ItemNames(Named(result, "Gaming")));
    }

    [Fact]
    public void TheCopySheKeptLastTimeIsRecognisedNextTime()
    {
        var mine = Collection(Scene("Just Chatting", Item("Camera"), Item("Chat")), Webcam(Depstech, "1920x1080", "Camera"));
        var incoming = Collection(Scene("Gaming", Item("Camera")), Webcam(CaptureCard, "1920x1080", "Camera"));
        var result = Apply(mine, Compare(mine, incoming));
        Assert.Contains("Camera (OBS)", Names(result));

        Assert.Empty(Compare(result, incoming, LedgerAfter(incoming, result)).Changes);
        Assert.Empty(Compare(result, incoming).Changes);
    }

    [Fact]
    public void SharedSourcesThatAreIdenticalAreNotDuplicated()
    {
        var current = Collection(Scene("One", Item("Camera")), Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "same" }));
        var incoming = Collection(Scene("Two", Item("Camera")), Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "same" }));
        var plan = Compare(current, incoming);

        Assert.DoesNotContain(plan.Changes, c => c.Id == "source:Camera");
    }

    [Fact]
    public void ACameraStreamStudioAlreadyUsesIsSharedInsteadOfOpenedTwice()
    {
        var mine = Collection(Scene("Just Chatting", Item("Webcam")), Webcam(Depstech, "1920x1080"));
        var incoming = Collection(
            Scene("Gaming", Item("Game Capture"), Item("Video Capture Device")),
            GameCapture(),
            Webcam(Depstech, "1280x720", "Video Capture Device"));

        var plan = Compare(mine, incoming);

        var gaming = Assert.Single(plan.Changes);
        Assert.Equal("new-scene:Gaming", gaming.Id);
        Assert.Contains("Uses your “Webcam” for “Video Capture Device” (same camera or capture card).", gaming.Preview, StringComparison.Ordinal);

        var result = Apply(mine, plan);
        Assert.Single(Sources(result), s => (string?)s["id"] == "dshow_input");
        Assert.Equal(["Game Capture", "Webcam"], ItemNames(Named(result, "Gaming")));
    }

    [Fact]
    public void AMicStreamStudioAlreadyHearsInEverySceneIsLeftOut()
    {
        var mine = Collection(Scene("Just Chatting"));
        mine["AuxAudioDevice1"] = Channel("Mic/Aux", "wasapi_input_capture", FakeMic);
        var incoming = Collection(
            Scene("Gaming", Item("Game Capture"), Item("Mic")),
            GameCapture(),
            Source("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = FakeMic.ToUpperInvariant() }));

        var plan = Compare(mine, incoming);

        var gaming = Assert.Single(plan.Changes);
        Assert.Contains("Leaves out “Mic”: Stream Studio already hears that microphone through “Mic/Aux”.", gaming.Preview, StringComparison.Ordinal);

        var result = Apply(mine, plan);
        Assert.DoesNotContain("Mic", Names(result));
        Assert.Equal(["Game Capture"], ItemNames(Named(result, "Gaming")));
    }

    [Fact]
    public void DesktopSoundChangedOnlyInObsIsUpdated()
    {
        const string HerUuid = "bbbbbbbb-0000-4000-8000-000000000001";
        var before = Collection(Scene("Just Chatting"));
        before["DesktopAudioDevice1"] = Channel("Desktop Audio", "wasapi_output_capture", "default");
        var mine = Clone(before);
        mine["DesktopAudioDevice1"]!["uuid"] = HerUuid;
        var ledger = LedgerAfter(before, mine);
        var after = Clone(before);
        after["DesktopAudioDevice1"]!["volume"] = 0.5;

        var plan = Compare(mine, after, ledger);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("channel:DesktopAudioDevice1", change.Id);
        Assert.Equal("“Desktop Audio” changed in OBS", change.Title);
        Assert.Equal(ChoiceKind.UseTheirs, change.DefaultChoice);

        var result = Apply(mine, plan);
        Assert.Equal(0.5, result["DesktopAudioDevice1"]!["volume"]!.GetValue<double>());
        Assert.Equal(HerUuid, (string?)result["DesktopAudioDevice1"]!["uuid"]);
    }

    [Fact]
    public void AMicThatsOnlyInObsIsOfferedUnlessStreamStudioAlreadyHearsIt()
    {
        var incoming = Collection(Scene("Just Chatting"));
        incoming["AuxAudioDevice1"] = Channel("Mic/Aux", "wasapi_input_capture", FakeMic);
        var mine = Collection(Scene("Just Chatting"));

        var plan = Compare(mine, incoming);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("channel:AuxAudioDevice1", change.Id);
        Assert.Equal("New in OBS: “Mic/Aux”", change.Title);
        Assert.Equal(ChoiceKind.UseTheirs, change.DefaultChoice);
        Assert.Equal("Mic/Aux", (string?)Apply(mine, plan)["AuxAudioDevice1"]!["name"]);

        var hearsIt = Collection(Scene("Just Chatting", Item("Microphone")), Source("Microphone", "wasapi_input_capture", new JsonObject { ["device_id"] = FakeMic }));
        var skip = Assert.Single(Compare(hearsIt, incoming).Changes, c => c.Id == "channel:AuxAudioDevice1");
        Assert.Equal(ChoiceKind.KeepMine, skip.DefaultChoice);
        Assert.Equal("Stream Studio already hears that microphone through “Microphone”.", skip.Summary);
    }

    [Fact]
    public void PrivateWidgetLinksMatchWhetherProtectedOrNotAndAreNeverShown()
    {
        var fromStreamlabs = Collection(Scene("Live", Item("Alert Box")), Widget("Alert Box", AlertBoxUrl));
        var mine = WebAddressSecrets.ProtectCollection(Clone(fromStreamlabs));
        Assert.Equal(string.Empty, (string?)Named(mine, "Alert Box")["settings"]!["url"]);

        Assert.Empty(Compare(mine, fromStreamlabs, origin: Streamlabs).Changes);

        var changed = Clone(fromStreamlabs);
        Named(changed, "Alert Box")["settings"]!["css"] = "body { color: red; }";
        ((JsonArray)changed["sources"]!).Add(Scene("Gaming", Item("Alert Box")));
        var plan = Compare(mine, changed, origin: Streamlabs);

        Assert.Contains(plan.Changes, c => c.Id == "source:Alert Box" && c.Title == "“Alert Box” is set up differently in Streamlabs");
        Assert.Contains(plan.Changes, c => c.Id == "new-scene:Gaming" && c.Preview.Contains("(Streamlabs alert box)", StringComparison.Ordinal));
        foreach (var text in plan.Changes.SelectMany(c => new[] { c.Title, c.Summary, c.Preview }))
        {
            Assert.DoesNotContain(StreamlabsWidgetFixtures.FakeToken, text, StringComparison.Ordinal);
            Assert.DoesNotContain("streamlabs.com", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void KeepingBothVersionsOfASceneMakesACopyWithItsOwnIdentity()
    {
        var mine = Parse("""
            { "name": "Stream Studio", "sources": [
              { "name": "Gaming", "id": "scene", "uuid": "cccccccc-0000-4000-8000-000000000001",
                "settings": { "items": [ { "name": "Webcam", "source_uuid": "cccccccc-0000-4000-8000-000000000002" } ] } },
              { "name": "Webcam", "id": "dshow_input", "uuid": "cccccccc-0000-4000-8000-000000000002", "settings": { "video_device_id": "fake-camera-1" } },
              { "name": "Brand", "id": "image_source", "uuid": "cccccccc-0000-4000-8000-000000000003", "settings": { "file": "C:\\Fake\\logo.png" } }
            ] }
            """);
        var incoming = Parse("""
            { "name": "Untitled", "sources": [
              { "name": "Gaming", "id": "scene", "uuid": "cccccccc-0000-4000-8000-000000000001",
                "settings": { "items": [
                  { "name": "Webcam", "source_uuid": "dddddddd-0000-4000-8000-000000000002" },
                  { "name": "Logo", "source_uuid": "cccccccc-0000-4000-8000-000000000003" } ] } },
              { "name": "Webcam", "id": "dshow_input", "uuid": "dddddddd-0000-4000-8000-000000000002", "settings": { "video_device_id": "fake-camera-1" } },
              { "name": "Logo", "id": "image_source", "uuid": "cccccccc-0000-4000-8000-000000000003", "settings": { "file": "C:\\Fake\\logo.png" } }
            ] }
            """);
        var plan = Compare(mine, incoming);
        var gaming = Assert.Single(plan.Changes);
        Assert.Equal("scene:Gaming", gaming.Id);
        Assert.Contains(gaming.Choices, c => c.Kind == ChoiceKind.KeepBoth);

        var result = Apply(mine, plan, Defaults(plan, ("scene:Gaming", ChoiceKind.KeepBoth)));

        var copy = Named(result, "Gaming (OBS)");
        Assert.Null(copy["uuid"]);
        Assert.Equal("cccccccc-0000-4000-8000-000000000001", (string?)Named(result, "Gaming")["uuid"]);
        Assert.Equal("cccccccc-0000-4000-8000-000000000003", (string?)Named(result, "Brand")["uuid"]);
        Assert.Null(Named(result, "Logo")["uuid"]);
        Assert.All(ItemsOf(copy).OfType<JsonObject>(), item => Assert.Null(item["source_uuid"]));
        var uuids = Sources(result).Select(s => (string?)s["uuid"]).OfType<string>().ToList();
        Assert.Equal(uuids.Count, uuids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void AGroupInANewSceneComesAlongWithWhatsInIt()
    {
        var mine = Collection(Scene("Just Chatting"));
        var incoming = Collection(
            Scene("Gaming", Item("Cam Frame")),
            Webcam("fake-camera-1", "1920x1080"),
            Source("Frame", "image_source", new JsonObject { ["file"] = @"C:\Fake\frame.png" }));
        incoming["groups"] = new JsonArray(Group("Cam Frame", Item("Webcam"), Item("Frame")));

        var result = Apply(mine, Compare(mine, incoming));

        Assert.Equal(["Cam Frame"], Names(result, "groups"));
        Assert.Equal(["Just Chatting", "Gaming", "Webcam", "Frame"], Names(result));
    }

    [Fact]
    public void SkippingEverythingLeavesHerScenesExactlyAsTheyWere()
    {
        var mine = Collection(Scene("Just Chatting", Item("Webcam")), Webcam(Depstech, "1920x1080"));
        var incoming = Collection(
            Scene("Just Chatting", Item("Webcam")),
            Webcam(Depstech, "1280x720"),
            Scene("Gaming", Item("Game Capture"), Item("Webcam")),
            GameCapture());
        var plan = Compare(mine, incoming);
        Assert.NotEmpty(plan.Changes);

        var result = Apply(mine, plan, plan.Changes.ToDictionary(c => c.Id, _ => ChoiceKind.KeepMine));

        Assert.True(JsonNode.DeepEquals(mine, result));
    }

    [Fact]
    public void AChoiceTheChangeDoesntOfferIsIgnored()
    {
        var plan = Compare(Collection(Scene("Just Chatting")), Collection(Scene("Just Chatting"), Scene("Gaming")));
        var change = Assert.Single(plan.Changes);

        Assert.Equal(ChoiceKind.UseTheirs, SceneImportComparer.ChoiceFor(change, new Dictionary<string, ChoiceKind> { [change.Id] = ChoiceKind.RemoveMine }));
        Assert.Equal(ChoiceKind.KeepMine, SceneImportComparer.ChoiceFor(change, new Dictionary<string, ChoiceKind> { [change.Id] = ChoiceKind.KeepMine }));
    }

    [Fact]
    public void ASceneSheSkippedIsntPushedOnHerAgain()
    {
        var mine = Collection(Scene("Just Chatting"));
        var incoming = Collection(Scene("Just Chatting"), Scene("Gaming", Item("Game Capture")), GameCapture());
        var plan = Compare(mine, incoming);
        var kept = Apply(mine, plan, plan.Changes.ToDictionary(c => c.Id, _ => ChoiceKind.KeepMine));
        var ledger = LedgerAfter(incoming, kept);

        var again = Assert.Single(Compare(kept, incoming, ledger).Changes);
        Assert.Equal(ChoiceKind.KeepMine, again.DefaultChoice);
        Assert.Equal("You skipped this scene last time.", again.Summary);

        var changedSince = Clone(incoming);
        ItemsOf(Named(changedSince, "Gaming"))[0]!["pos"] = Vec(100, 100);
        var changed = Assert.Single(Compare(kept, changedSince, ledger).Changes);
        Assert.Equal("You skipped this scene last time. It has changed in OBS since then.", changed.Summary);
    }

    [Fact]
    public void ASceneNamedLikeOneOfHerSourcesComesOverWithTheAppsName()
    {
        var mine = Collection(Scene("Just Chatting"), Source("Gaming", "image_source", new JsonObject { ["file"] = @"C:\Fake\gaming.png" }));
        var incoming = Collection(Scene("Just Chatting"), Scene("Gaming", Item("Game Capture")), GameCapture());

        var plan = Compare(mine, incoming);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("new-scene:Gaming (OBS)", change.Id);
        Assert.Equal("New scene: “Gaming (OBS)”", change.Title);
        var result = Apply(mine, plan);
        Assert.Equal("image_source", (string?)Named(result, "Gaming")["id"]);
        Assert.Equal("scene", (string?)Named(result, "Gaming (OBS)")["id"]);
        Assert.Equal(Names(result).Count, Names(result).Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(Compare(result, incoming, LedgerAfter(incoming, result)).Changes);
    }

    [Fact]
    public void SourcesNoSceneShowsAreNotOffered()
    {
        var mine = Collection(Scene("Just Chatting"));
        var incoming = Collection(Scene("Just Chatting"), Source("Old Logo", "image_source", new JsonObject { ["file"] = @"C:\Fake\old.png" }));

        Assert.Empty(Compare(mine, incoming).Changes);
    }

    [Fact]
    public void ScenesCopiedBeforeTikTokLayoutsCameOverTakeThemWithoutCopyingAnythingTwice()
    {
        var incoming = PhoneLayoutCollection();
        var (copied, ledger) = CopiedBefore050(incoming);
        Assert.Equal(Names(incoming).Order(StringComparer.Ordinal), Names(copied).Order(StringComparer.Ordinal));
        Assert.Empty(TikTokLayouts(copied));

        var plan = Compare(copied, incoming, ledger, origin: Streamlabs);

        Assert.Equal(["tiktok:Gameplay", "tiktok:Just Chatting"], plan.Changes.Select(c => c.Id).ToArray());
        Assert.All(plan.Changes, change =>
        {
            Assert.Equal(ChangeKind.TikTokLayout, change.Kind);
            Assert.False(change.IsConflict);
            Assert.Equal(ChoiceKind.UseTheirs, change.DefaultChoice);
            Assert.Equal(["Bring it over", "Skip"], change.Choices.Select(c => c.Label).ToArray());
        });
        Assert.Equal("TikTok layout for “Gameplay”", plan.Changes[0].Title);
        Assert.Equal("Your vertical (phone) layout in Streamlabs can decide what TikTok viewers see in this scene. Your Twitch layout stays as it is.", plan.Changes[0].Summary);
        Assert.Equal("Places 2 things where your vertical (phone) layout has them, and hides 1 on TikTok.", plan.Changes[0].Preview);
        Assert.Equal("Places 1 thing where your vertical (phone) layout has it.", plan.Changes[1].Preview);

        var result = Apply(copied, plan);

        Assert.Equal(Names(copied), Names(result));
        Assert.Equal(["Gameplay", "Just Chatting"], OrderOf(copied));
        Assert.Equal(OrderOf(copied), OrderOf(result));
        Assert.Equal(copied.ToJsonString(), WithoutTikTok(Clone(result)).ToJsonString());
        Assert.Equal(TikTokLayouts(incoming), TikTokLayouts(result));

        var after = StreamlabsLedgerAfter(incoming, result);
        Assert.Empty(Compare(result, incoming, after, origin: Streamlabs).Changes);

        // The engine saves every item with private settings, and the TikTok layout's numbers as floats.
        var saved = Clone(result);
        foreach (var item in Sources(saved).Where(s => (string?)s["id"] == "scene").SelectMany(s => ItemsOf(s).OfType<JsonObject>()))
        {
            item["private_settings"] ??= new JsonObject();
        }

        TikTokOf(saved, "Gameplay", "Webcam")!["transform"]!["positionX"] = 540.0000152587891;
        Assert.Empty(Compare(saved, incoming, after, origin: Streamlabs).Changes);
    }

    [Fact]
    public void BringingTheTikTokLayoutOverKeepsWhatSheMovedForTwitch()
    {
        var incoming = PhoneLayoutCollection();
        var (copied, ledger) = CopiedBefore050(incoming);
        ItemNamed(copied, "Gameplay", "Logo")["pos"] = Vec(1700, 900);

        var plan = Compare(copied, incoming, ledger, origin: Streamlabs);

        Assert.Equal(["tiktok:Gameplay", "tiktok:Just Chatting"], plan.Changes.Select(c => c.Id).ToArray());
        var result = Apply(copied, plan);
        Assert.Equal(1700, (double)ItemNamed(result, "Gameplay", "Logo")["pos"]!["x"]!);
        Assert.Equal(100, (double)TikTokOf(result, "Gameplay", "Logo")!["transform"]!["positionX"]!);
        Assert.Equal(TikTokLayouts(incoming), TikTokLayouts(result));
    }

    [Fact]
    public void ATikTokLayoutSheArrangedHerselfStaysUnlessSheChoosesTheStreamlabsOne()
    {
        var incoming = PhoneLayoutCollection();
        var (copied, ledger) = CopiedBefore050(incoming);
        OnTikTok(ItemNamed(copied, "Gameplay", "Webcam"), 0, 1000);

        var plan = Compare(copied, incoming, ledger, origin: Streamlabs);

        Assert.Equal(["tiktok:Gameplay", "tiktok:Just Chatting"], plan.Changes.Select(c => c.Id).ToArray());
        var conflict = plan.Changes[0];
        Assert.True(conflict.IsConflict);
        Assert.Equal("TikTok layout for “Gameplay” is different in Streamlabs", conflict.Title);
        Assert.Equal("You've arranged what TikTok viewers see in this scene yourself. Stream Studio keeps yours unless you pick something else.", conflict.Summary);
        Assert.Equal(ChoiceKind.KeepMine, conflict.DefaultChoice);
        Assert.Equal(["Keep mine", "Use the Streamlabs version"], conflict.Choices.Select(c => c.Label).ToArray());

        var kept = Apply(copied, plan);
        Assert.Equal(1000, (double)TikTokOf(kept, "Gameplay", "Webcam")!["transform"]!["positionY"]!);
        Assert.Null(TikTokOf(kept, "Gameplay", "Logo"));
        Assert.NotNull(TikTokOf(kept, "Just Chatting", "Webcam"));

        var theirs = Apply(copied, plan, Defaults(plan, ("tiktok:Gameplay", ChoiceKind.UseTheirs)));
        Assert.Equal(TikTokLayouts(incoming), TikTokLayouts(theirs));
    }

    [Fact]
    public void AStreamlabsChangeToTheTwitchLayoutAndTheTikTokLayoutAreSeparateChoices()
    {
        var incoming = PhoneLayoutCollection();
        var (copied, ledger) = CopiedBefore050(incoming);
        ItemNamed(incoming, "Gameplay", "Logo")["pos"] = Vec(40, 40);

        var plan = Compare(copied, incoming, ledger, origin: Streamlabs);

        Assert.Equal(["scene:Gameplay", "tiktok:Gameplay", "tiktok:Just Chatting"], plan.Changes.Select(c => c.Id).ToArray());
        Assert.Equal(ChoiceKind.UseTheirs, plan.Changes[0].DefaultChoice);

        var twitchOnly = Apply(copied, plan, Defaults(plan, ("tiktok:Gameplay", ChoiceKind.KeepMine)));
        Assert.Equal(Names(copied), Names(twitchOnly));
        Assert.Equal(40, (double)ItemNamed(twitchOnly, "Gameplay", "Logo")["pos"]!["x"]!);
        Assert.DoesNotContain(TikTokLayouts(twitchOnly), layout => layout.StartsWith("Gameplay/", StringComparison.Ordinal));
        Assert.Contains(TikTokLayouts(twitchOnly), layout => layout.StartsWith("Just Chatting/", StringComparison.Ordinal));
        Assert.Empty(Compare(twitchOnly, incoming, StreamlabsLedgerAfter(incoming, twitchOnly), origin: Streamlabs).Changes);

        var both = Apply(copied, plan);
        Assert.Equal(Names(copied), Names(both));
        Assert.Equal(40, (double)ItemNamed(both, "Gameplay", "Logo")["pos"]!["x"]!);
        Assert.Equal(TikTokLayouts(incoming), TikTokLayouts(both));
    }

    [Fact]
    public void AChangedPhoneLayoutUpdatesATikTokLayoutSheHasntTouched()
    {
        var incoming = PhoneLayoutCollection();
        var (copied, ledger) = CopiedBefore050(incoming);
        var current = Apply(copied, Compare(copied, incoming, ledger, origin: Streamlabs));
        var after = StreamlabsLedgerAfter(incoming, current);
        var changed = Clone(incoming);
        TikTokOf(changed, "Gameplay", "Logo")!["transform"]!["positionX"] = 200.0;

        var plan = Compare(current, changed, after, origin: Streamlabs);

        var update = Assert.Single(plan.Changes);
        Assert.Equal("tiktok:Gameplay", update.Id);
        Assert.False(update.IsConflict);
        Assert.Equal("TikTok layout for “Gameplay” changed in Streamlabs", update.Title);
        Assert.Equal(["Update it", "Keep mine"], update.Choices.Select(c => c.Label).ToArray());
        Assert.Equal(200, (double)TikTokOf(Apply(current, plan), "Gameplay", "Logo")!["transform"]!["positionX"]!);

        OnTikTok(ItemNamed(current, "Gameplay", "Webcam"), 10, 10);
        var both = Assert.Single(Compare(current, changed, after, origin: Streamlabs).Changes);
        Assert.Equal("TikTok layout for “Gameplay” changed in both apps", both.Title);
        Assert.True(both.IsConflict);
        Assert.Equal(ChoiceKind.KeepMine, both.DefaultChoice);
    }

    [Fact]
    public void UpdatingASceneFromObsKeepsTheTikTokLayoutSheArranged()
    {
        var incoming = Collection(Scene("Gameplay", Item("Game Capture"), At(Item("Webcam"), 1500, 800)), GameCapture(), Webcam(Depstech, "1920x1080"));
        var mine = Clone(incoming);
        var ledger = LedgerAfter(incoming, mine);
        OnTikTok(ItemNamed(mine, "Gameplay", "Webcam"), 540, 1500);
        var changed = Clone(incoming);
        ItemNamed(changed, "Gameplay", "Webcam")["pos"] = Vec(1400, 700);

        var plan = Compare(mine, changed, ledger);

        Assert.Equal("scene:Gameplay", Assert.Single(plan.Changes).Id);
        var result = Apply(mine, plan);
        Assert.Equal(1400, (double)ItemNamed(result, "Gameplay", "Webcam")["pos"]!["x"]!);
        Assert.Equal(540, (double)TikTokOf(result, "Gameplay", "Webcam")!["transform"]!["positionX"]!);
    }

    [Fact]
    public void AChatBoxSheChoseToShowOnTikTokStaysShownWhenTheSceneUpdates()
    {
        var chatBoxUrl = "https://streamlabs.com/widgets/chat-box/v1/" + StreamlabsWidgetFixtures.FakeToken;
        var incoming = Collection(Scene("Gameplay", Item("Game Capture"), At(Item("Chat box"), 1400, 100)), GameCapture(), Widget("Chat box", chatBoxUrl));
        var mine = Clone(incoming);
        var ledger = LedgerAfter(incoming, mine);
        ShownOnTikTok(ItemNamed(mine, "Gameplay", "Chat box"));

        Assert.Empty(Compare(mine, incoming, ledger).Changes);

        var changed = Clone(incoming);
        ItemNamed(changed, "Gameplay", "Chat box")["pos"] = Vec(1300, 100);
        var plan = Compare(mine, changed, ledger);

        Assert.Equal("scene:Gameplay", Assert.Single(plan.Changes).Id);
        var result = Apply(mine, plan);
        Assert.Equal(1300, (double)ItemNamed(result, "Gameplay", "Chat box")["pos"]!["x"]!);
        Assert.Equal("""{"shown":true}""", TikTokOf(result, "Gameplay", "Chat box")!.ToJsonString());
    }

    private static SceneImportPlan Compare(JsonObject current, JsonObject incoming, ImportLedger? ledger = null, bool legacy = false, SceneImportOrigin? origin = null) =>
        SceneImportComparer.Compare(new SceneImportCompareInput(origin ?? Obs, current, incoming, ledger ?? new ImportLedger(), Now, legacy));

    private static ImportLedger LedgerAfter(JsonObject incoming, JsonObject saved)
    {
        var ledger = new ImportLedger();
        ledger.Origins[Obs.Key] = SceneImportComparer.BuildLedger(Obs, incoming, saved);
        return ledger;
    }

    private static JsonObject Apply(JsonObject current, SceneImportPlan plan, Dictionary<string, ChoiceKind>? choices = null) =>
        SceneImportComparer.ApplyChoices(current, plan, choices ?? Defaults(plan));

    private static Dictionary<string, ChoiceKind> Defaults(SceneImportPlan plan, params (string Id, ChoiceKind Choice)[] overrides)
    {
        var choices = plan.Changes.ToDictionary(c => c.Id, c => c.DefaultChoice);
        foreach (var (id, choice) in overrides)
        {
            choices[id] = choice;
        }

        return choices;
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static JsonObject Clone(JsonObject collection) => (JsonObject)collection.DeepClone();

    private static IEnumerable<JsonObject> Sources(JsonObject root, string container = "sources") =>
        root[container] is JsonArray array ? array.OfType<JsonObject>() : [];

    private static List<string> Names(JsonObject root, string container = "sources") =>
        [.. Sources(root, container).Select(s => (string?)s["name"] ?? string.Empty)];

    private static JsonObject Named(JsonObject root, string name) =>
        Sources(root).Concat(Sources(root, "groups")).Single(s => (string?)s["name"] == name);

    private static JsonArray ItemsOf(JsonObject scene) => (JsonArray)scene["settings"]!["items"]!;

    private static List<string> ItemNames(JsonObject scene) =>
        [.. ItemsOf(scene).OfType<JsonObject>().Select(i => (string?)i["name"] ?? string.Empty)];

    private static List<string> OrderOf(JsonObject root) =>
        [.. ((JsonArray)root["scene_order"]!).OfType<JsonObject>().Select(o => (string?)o["name"] ?? string.Empty)];

    private static JsonArray Order(params string[] names) => new([.. names.Select(n => (JsonNode)new JsonObject { ["name"] = n })]);

    private static JsonObject Vec(double x, double y) => new() { ["x"] = x, ["y"] = y };

    private static JsonObject Collection(params JsonObject[] sources) => new()
    {
        ["name"] = "Test",
        ["sources"] = new JsonArray([.. sources]),
    };

    private static JsonObject Scene(string name, params JsonObject[] items) => new()
    {
        ["name"] = name,
        ["id"] = "scene",
        ["settings"] = new JsonObject { ["items"] = new JsonArray([.. items]) },
    };

    private static JsonObject Group(string name, params JsonObject[] items) => new()
    {
        ["name"] = name,
        ["id"] = "group",
        ["settings"] = new JsonObject { ["items"] = new JsonArray([.. items]) },
    };

    private static JsonObject Source(string name, string kind, JsonObject? settings = null) => new()
    {
        ["name"] = name,
        ["id"] = kind,
        ["settings"] = settings ?? [],
    };

    private static JsonObject Webcam(string device, string resolution, string name = "Webcam") =>
        Source(name, "dshow_input", new JsonObject { ["video_device_id"] = device, ["res_type"] = 1, ["resolution"] = resolution });

    private static JsonObject GameCapture() => Source("Game Capture", "game_capture", new JsonObject { ["capture_mode"] = "any_fullscreen" });

    private static JsonObject Widget(string name, string url) =>
        Source(name, "browser_source", new JsonObject { ["url"] = url, ["width"] = 800, ["height"] = 600, ["css"] = string.Empty });

    private static JsonObject Channel(string name, string kind, string deviceId) => new()
    {
        ["name"] = name,
        ["id"] = kind,
        ["settings"] = new JsonObject { ["device_id"] = deviceId },
    };

    private static JsonObject Item(string sourceName) => new()
    {
        ["name"] = sourceName,
        ["visible"] = true,
    };

    private static JsonObject At(JsonObject item, double x, double y)
    {
        item["pos"] = Vec(x, y);
        return item;
    }

    internal static JsonObject ItemNamed(JsonObject root, string scene, string item) =>
        ItemsOf(Named(root, scene)).OfType<JsonObject>().Single(i => (string?)i["name"] == item);

    private static JsonObject OnTikTok(JsonObject item, double x, double y)
    {
        item["private_settings"] = new JsonObject
        {
            [EngineProtocol.TikTokArrangementKey] = new JsonObject
            {
                ["transform"] = new JsonObject
                {
                    ["positionX"] = x,
                    ["positionY"] = y,
                    ["rotation"] = 0.0,
                    ["scaleX"] = 1.5,
                    ["scaleY"] = 1.5,
                    ["alignment"] = 5,
                    ["boundsType"] = "OBS_BOUNDS_NONE",
                },
            },
        };
        return item;
    }

    private static JsonObject HiddenOnTikTok(JsonObject item)
    {
        item["private_settings"] = new JsonObject { [EngineProtocol.TikTokArrangementKey] = new JsonObject { ["shown"] = false } };
        return item;
    }

    private static JsonObject ShownOnTikTok(JsonObject item)
    {
        item["private_settings"] = new JsonObject { [EngineProtocol.TikTokArrangementKey] = new JsonObject { ["shown"] = true } };
        return item;
    }

    internal static JsonObject? TikTokOf(JsonObject root, string scene, string item) =>
        ItemNamed(root, scene, item)["private_settings"]?[EngineProtocol.TikTokArrangementKey]?.AsObject();

    internal static JsonObject WithoutTikTok(JsonObject root)
    {
        foreach (var item in Sources(root).Concat(Sources(root, "groups")).Where(s => (string?)s["id"] is "scene" or "group").SelectMany(s => ItemsOf(s).OfType<JsonObject>()))
        {
            if (item["private_settings"] is JsonObject settings)
            {
                settings.Remove(EngineProtocol.TikTokArrangementKey);
                if (settings.Count == 0)
                {
                    item.Remove("private_settings");
                }
            }
        }

        return root;
    }

    // Every scene's TikTok layout, item by item, in a stable order.
    internal static List<string> TikTokLayouts(JsonObject root) =>
        [.. Sources(root).Where(s => (string?)s["id"] == "scene")
            .SelectMany(s => ItemsOf(s).OfType<JsonObject>()
                .Where(i => i["private_settings"]?[EngineProtocol.TikTokArrangementKey] is not null)
                .Select(i => $"{(string?)s["name"]}/{(string?)i["name"]}: {i["private_settings"]![EngineProtocol.TikTokArrangementKey]!.ToJsonString()}"))
            .Order(StringComparer.Ordinal)];

    // A Streamlabs collection with a vertical (phone) layout, as the converter brings it over.
    internal static JsonObject PhoneLayoutCollection()
    {
        var collection = Collection(
            Scene("Gameplay",
                At(Item("Game Capture"), 0, 0),
                OnTikTok(At(Item("Webcam"), 1500, 800), 540, 1500),
                OnTikTok(At(Item("Logo"), 20, 20), 100, 100),
                HiddenOnTikTok(At(Item("Alert box"), 600, 0))),
            Scene("Just Chatting", OnTikTok(At(Item("Webcam"), 0, 0), 0, 0), At(Item("Alert box"), 600, 0)),
            GameCapture(),
            Webcam(Depstech, "1920x1080"),
            Source("Logo", "image_source", new JsonObject { ["file"] = @"C:\Fake\logo.png" }),
            Widget("Alert box", AlertBoxUrl));
        collection["scene_order"] = Order("Gameplay", "Just Chatting");
        return collection;
    }

    // What 0.4.0 left after copying the collection: the scenes without TikTok layouts, and a ledger without them.
    private static (JsonObject Copied, ImportLedger Ledger) CopiedBefore050(JsonObject incoming)
    {
        var before = WithoutTikTok(Clone(incoming));
        var empty = Collection();
        empty["scene_order"] = new JsonArray();
        var copied = Apply(empty, Compare(empty, before, origin: Streamlabs));
        var origin = SceneImportComparer.BuildLedger(Streamlabs, before, copied);
        origin.TikTok.Clear();
        var ledger = new ImportLedger();
        ledger.Origins[Streamlabs.Key] = origin;
        return (copied, ledger);
    }

    private static ImportLedger StreamlabsLedgerAfter(JsonObject incoming, JsonObject saved)
    {
        var ledger = new ImportLedger();
        ledger.Origins[Streamlabs.Key] = SceneImportComparer.BuildLedger(Streamlabs, incoming, saved);
        return ledger;
    }
}
