using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Secrets;
using ChangeKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChangeKind;
using ChoiceKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChoiceKind;

namespace StreamStudio.Core.Engine.Import.Reimport;

// LegacyImported: her scenes came over from this app before Stream Studio kept a ledger (0.3), so scenes that
// are missing there may be ones she removed there.
internal sealed record SceneImportCompareInput(
    SceneImportOrigin Origin,
    JsonObject CurrentCollection,
    JsonObject IncomingCollection,
    ImportLedger Ledger,
    DateTimeOffset Now,
    bool LegacyImported = false);

/// <summary>
/// Finds what really changed between Stream Studio's scenes and the scenes in OBS or Streamlabs, and applies her choices.
/// Collections are compared the way libobs loads them, and a ledger remembers what both sides looked like after the last
/// bring-over, so a change made in only one app is told apart from a change made in both.
/// </summary>
internal static partial class SceneImportComparer
{
    private const int MaxPreviewItems = 8;
    private const int MaxUsedIn = 3;

    private const string NewScenePrefix = "new-scene:";
    private const string ScenePrefix = "scene:";
    private const string RenameScenePrefix = "rename-scene:";
    private const string RemovedScenePrefix = "removed-scene:";
    private const string SourcePrefix = "source:";
    private const string ChannelPrefix = "channel:";

    /// <summary>Her choice for a change, if it's one the change offers; otherwise its default.</summary>
    internal static ChoiceKind ChoiceFor(SceneImportChange change, IReadOnlyDictionary<string, ChoiceKind> choices) =>
        choices.TryGetValue(change.Id, out var chosen) && change.Choices.Any(c => c.Kind == chosen) ? chosen : change.DefaultChoice;

    public static SceneImportPlan Compare(SceneImportCompareInput input, IReadOnlyList<ObsImportNote>? notes = null)
    {
        var origin = input.Origin;
        var app = origin.AppName;
        var p = Prepare(input.CurrentCollection, input.IncomingCollection, origin);
        var hashes = new HashCache();
        var ledger = input.Ledger.Origins?.GetValueOrDefault(origin.Key);
        var users = UsersByName(p.TheirIndex);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var renames = FindRenames(p, ledger, hashes);
        var renamedMine = new HashSet<string>(renames.Values.Select(r => r.Mine.Name), StringComparer.Ordinal);
        var changes = new List<SceneImportChange>();

        AddSceneChanges(p, renames, ledger, hashes, changed, changes, app);
        AddRemovedSceneChanges(input, p, ledger, hashes, renamedMine, changes, app);
        AddSourceChanges(origin, p, ledger, hashes, users, changed, changes, app);

        foreach (var key in ObsImportMapper.GlobalAudioKeys)
        {
            if (!p.TheirIndex.Channels.TryGetValue(key, out var theirs))
            {
                continue;
            }

            changes.AddRange(ChannelChange(p, key, theirs, LedgerItem(ledger?.Channels, key), hashes, app));
        }

        return new SceneImportPlan(origin, (JsonObject)input.IncomingCollection.DeepClone(), changes, notes ?? [], input.Now);
    }

    /// <summary>Renamed, new and changed scenes, with a changed TikTok layout after each.</summary>
    private static void AddSceneChanges(Prepared p, Dictionary<string, (Entry Mine, bool SameLayout)> renames, OriginLedger? ledger, HashCache hashes, HashSet<string> changed, List<SceneImportChange> changes, string app)
    {
        foreach (var theirs in p.TheirIndex.Scenes)
        {
            var name = theirs.Name;
            if (renames.TryGetValue(name, out var rename))
            {
                changed.Add(name);
                changes.Add(new SceneImportChange(
                    RenameScenePrefix + name, ChangeKind.RenamedScene, name,
                    $"“{rename.Mine.Name}” may now be called “{name}” in {app}",
                    rename.SameLayout ? "It has the same things in it, just a new name." : "It has the same sources, arranged differently.",
                    ScenePreview(p, theirs, theirsFirst: true), false, ChoiceKind.KeepMine,
                    [Choice(ChoiceKind.RenameMine, "Rename mine"), Choice(ChoiceKind.KeepBoth, "Keep both"), Choice(ChoiceKind.KeepMine, "Keep mine")],
                    rename.Mine.Name));
                continue;
            }

            var mine = p.MineIndex.ByName.GetValueOrDefault(name);
            if (mine is null)
            {
                changed.Add(name);
                changes.Add(NewSceneChange(theirs, ScenePreview(p, theirs, theirsFirst: true), LedgerItem(ledger?.Scenes, name), hashes, app));
                continue;
            }

            if (mine.Category != Category.Scene)
            {
                continue;
            }

            var tikTok = TikTokChange(theirs, mine, LedgerItem(ledger?.TikTok, name), app);
            var verdict = ThreeWay(hashes.Get(mine), hashes.Get(theirs), LedgerItem(ledger?.Scenes, name));
            if (verdict is Verdict.Same or Verdict.NotChangedThere)
            {
                if (tikTok is not null)
                {
                    changes.Add(tikTok);
                }

                continue;
            }

            changed.Add(name);
            var preview = ScenePreview(p, theirs, theirsFirst: true);
            changes.Add(verdict == Verdict.SafeUpdate
                ? new SceneImportChange(
                    ScenePrefix + name, ChangeKind.ChangedScene, name, $"“{name}” changed in {app}",
                    "You haven't changed this scene in Stream Studio since it came over, so it's safe to update.",
                    preview, false, ChoiceKind.UseTheirs,
                    [Choice(ChoiceKind.UseTheirs, "Update it"), Choice(ChoiceKind.KeepMine, "Keep mine")])
                : ConflictChange(
                    ScenePrefix + name, name, verdict, "this scene", preview, app,
                    [Choice(ChoiceKind.KeepMine, "Keep mine"), Choice(ChoiceKind.UseTheirs, $"Use the {app} version"), Choice(ChoiceKind.KeepBoth, "Keep both")]));
            if (tikTok is not null)
            {
                changes.Add(tikTok);
            }
        }
    }

    /// <summary>Scenes she has that the other app no longer has.</summary>
    private static void AddRemovedSceneChanges(SceneImportCompareInput input, Prepared p, OriginLedger? ledger, HashCache hashes, HashSet<string> renamedMine, List<SceneImportChange> changes, string app)
    {
        foreach (var mine in p.MineIndex.Scenes)
        {
            if (p.TheirIndex.Has(mine.Name) || renamedMine.Contains(mine.Name))
            {
                continue;
            }

            var savedHash = LedgerItem(ledger?.Scenes, mine.Name)?.SavedHash;
            var known = !string.IsNullOrEmpty(savedHash);
            if (!known && !input.LegacyImported)
            {
                continue;
            }

            var summary = $"If you removed it in {app}, you can remove it here too.";
            if (known && hashes.Get(mine) != savedHash)
            {
                summary += " You've changed it in Stream Studio since it came over.";
            }

            if (!known)
            {
                summary += " If you made it in Stream Studio, keep it.";
            }

            changes.Add(new SceneImportChange(
                RemovedScenePrefix + mine.Name, ChangeKind.RemovedScene, mine.Name,
                known ? $"“{mine.Name}” isn't in {app} any more" : $"“{mine.Name}” isn't in {app}",
                summary, ScenePreview(p, mine, theirsFirst: false), true, ChoiceKind.KeepMine,
                [Choice(ChoiceKind.KeepMine, "Keep it"), Choice(ChoiceKind.RemoveMine, "Remove it")]));
        }
    }

    /// <summary>Changed groups and sources, and sources that clash by name.</summary>
    private static void AddSourceChanges(SceneImportOrigin origin, Prepared p, OriginLedger? ledger, HashCache hashes, Dictionary<string, List<string>> users, HashSet<string> changed, List<SceneImportChange> changes, string app)
    {
        foreach (var group in p.TheirIndex.Groups)
        {
            if (!p.MineIndex.Has(group.Name))
            {
                changed.Add(group.Name);
            }
        }

        foreach (var theirs in p.TheirIndex.Groups.Concat(p.TheirIndex.Inputs))
        {
            var name = theirs.Name;
            if (p.MineIndex.Find(name, theirs.Category) is not { } mine)
            {
                continue;
            }

            var verdict = ThreeWay(hashes.Get(mine), hashes.Get(theirs), LedgerItem(ledger?.Sources, name));
            if (verdict is Verdict.Same or Verdict.NotChangedThere)
            {
                continue;
            }

            var id = SourcePrefix + name;
            var preview = SourcePreview(theirs, users);
            var device = DeviceIdentity(theirs.Source);
            var shownInChangedScene = users.TryGetValue(name, out var usedIn) && usedIn.Any(changed.Contains);
            var offerKeepBoth = shownInChangedScene && !(device is not null && device == DeviceIdentity(mine.Source));
            var keepMine = Choice(ChoiceKind.KeepMine, "Keep mine");
            var useTheirs = Choice(ChoiceKind.UseTheirs, $"Use the {app} version");
            var keepBoth = Choice(ChoiceKind.KeepBoth, "Keep both");
            IReadOnlyList<SceneImportChoice> conflictChoices = offerKeepBoth ? [keepMine, useTheirs, keepBoth] : [keepMine, useTheirs];
            if (verdict == Verdict.SafeUpdate)
            {
                changes.Add(new SceneImportChange(
                    id, ChangeKind.ChangedSource, name, $"“{name}” changed in {app}",
                    "You haven't changed it in Stream Studio since it came over, so it's safe to update.",
                    preview, false, ChoiceKind.UseTheirs, [Choice(ChoiceKind.UseTheirs, "Update it"), keepMine]));
            }
            else if (verdict is Verdict.ChangedInBoth or Verdict.ChangedAgain)
            {
                changes.Add(ConflictChange(id, name, verdict, "it", preview, app, conflictChoices));
            }
            else if (theirs.Category == Category.Input && offerKeepBoth && Identity(theirs.Source) != Identity(mine.Source))
            {
                var comesAs = UniqueName(name + origin.Suffix, p.MineIndex.ByName.Keys.Concat(p.TheirIndex.ByName.Keys));
                changes.Add(new SceneImportChange(
                    id, ChangeKind.Conflict, name, $"Two different things are called “{name}”",
                    $"Stream Studio will keep both: yours stays “{name}” and the {app} one comes over as “{comesAs}”.",
                    preview, true, ChoiceKind.KeepBoth, [keepBoth, keepMine, useTheirs]));
            }
            else
            {
                changes.Add(SetUpDifferently(id, name, preview, app, conflictChoices));
            }

            if (theirs.Category == Category.Group)
            {
                changed.Add(name);
            }
        }
    }

    private static IEnumerable<SceneImportChange> ChannelChange(Prepared p, string key, Entry theirs, ImportLedgerItem? last, HashCache hashes, string app)
    {
        var name = theirs.Name;
        var id = ChannelPrefix + key;
        var preview = key.StartsWith("Desktop", StringComparison.Ordinal)
            ? "Desktop sound that's on in every scene."
            : "A microphone that's on in every scene.";
        if (p.MineIndex.Channels.TryGetValue(key, out var mine))
        {
            var verdict = ThreeWay(hashes.Get(mine), hashes.Get(theirs), last);
            if (verdict is Verdict.Same or Verdict.NotChangedThere)
            {
                yield break;
            }

            IReadOnlyList<SceneImportChoice> choices = [Choice(ChoiceKind.KeepMine, "Keep mine"), Choice(ChoiceKind.UseTheirs, $"Use the {app} version")];
            yield return verdict switch
            {
                Verdict.SafeUpdate => new SceneImportChange(
                    id, ChangeKind.ChangedSource, name, $"“{name}” changed in {app}",
                    "You haven't changed it in Stream Studio since it came over, so it's safe to update.",
                    preview, false, ChoiceKind.UseTheirs,
                    [Choice(ChoiceKind.UseTheirs, "Update it"), Choice(ChoiceKind.KeepMine, "Keep mine")]),
                Verdict.ChangedInBoth or Verdict.ChangedAgain => ConflictChange(id, name, verdict, "it", preview, app, choices),
                _ => SetUpDifferently(id, name, preview, app, choices),
            };
            yield break;
        }

        var summary = $"It's in {app} but not in Stream Studio yet.";
        var defaultChoice = ChoiceKind.UseTheirs;
        var device = DeviceIdentity(theirs.Source);
        var hearing = device is null
            ? null
            : p.MineIndex.Inputs.Concat(p.MineIndex.Channels.Values).FirstOrDefault(m => DeviceIdentity(m.Source) == device);
        if (hearing is not null)
        {
            defaultChoice = ChoiceKind.KeepMine;
            summary = $"Stream Studio already hears that {DeviceWords(theirs.Source)} through “{hearing.Name}”.";
        }
        else if (last is not null)
        {
            defaultChoice = ChoiceKind.KeepMine;
            summary = string.IsNullOrEmpty(last.SavedHash) ? "You skipped this last time." : "It came over before, but it isn't in Stream Studio now.";
        }

        yield return new SceneImportChange(
            id, ChangeKind.ChangedSource, name, $"New in {app}: “{name}”", summary, preview, false, defaultChoice,
            [Choice(ChoiceKind.UseTheirs, "Bring it over"), Choice(ChoiceKind.KeepMine, "Skip")]);
    }

    private static SceneImportChange NewSceneChange(Entry theirs, string preview, ImportLedgerItem? last, HashCache hashes, string app)
    {
        var summary = $"It's in {app} but not in Stream Studio yet.";
        var choice = ChoiceKind.UseTheirs;
        if (last is not null)
        {
            choice = ChoiceKind.KeepMine;
            summary = string.IsNullOrEmpty(last.SavedHash) ? "You skipped this scene last time." : "It came over before, but it isn't in Stream Studio now.";
            if (hashes.Get(theirs) != last.IncomingHash)
            {
                summary += $" It has changed in {app} since then.";
            }
        }

        return new SceneImportChange(
            NewScenePrefix + theirs.Name, ChangeKind.NewScene, theirs.Name, $"New scene: “{theirs.Name}”", summary, preview, false, choice,
            [Choice(ChoiceKind.UseTheirs, "Bring it over"), Choice(ChoiceKind.KeepMine, "Skip")]);
    }

    private static SceneImportChange ConflictChange(string id, string name, Verdict verdict, string thing, string preview, string app, IReadOnlyList<SceneImportChoice> choices)
    {
        var (title, summary) = verdict switch
        {
            Verdict.ChangedInBoth => ($"“{name}” changed in both apps", $"You changed {thing} in Stream Studio and in {app}."),
            Verdict.ChangedAgain => ($"“{name}” changed in {app} again", $"You kept your own version last time, and it has changed in {app} since."),
            _ => ($"“{name}” is different in {app}", $"{Capitalize(thing)} isn't the same in the two apps."),
        };
        return new SceneImportChange(
            id, ChangeKind.Conflict, name, title, summary + " Stream Studio keeps yours unless you pick something else.",
            preview, true, ChoiceKind.KeepMine, choices);
    }

    private static SceneImportChange SetUpDifferently(string id, string name, string preview, string app, IReadOnlyList<SceneImportChoice> choices) =>
        new(id, ChangeKind.Conflict, name, $"“{name}” is set up differently in {app}",
            "The settings don't match. Stream Studio keeps yours unless you pick something else.",
            preview, true, ChoiceKind.KeepMine, choices);

    private static SceneImportChoice Choice(ChoiceKind kind, string label) => new(kind, label);

    // A scene that's only in the other app may be one of hers with a new name: same contents first, then same sources.
    private static Dictionary<string, (Entry Mine, bool SameLayout)> FindRenames(Prepared p, OriginLedger? ledger, HashCache hashes)
    {
        var renames = new Dictionary<string, (Entry Mine, bool SameLayout)>(StringComparer.Ordinal);
        var incoming = p.TheirIndex.Scenes.Where(t => !p.MineIndex.Has(t.Name) && ItemRefs(t.Source).Count > 0).ToList();
        var cameOver = ledger?.Scenes is { Count: > 0 } scenes ? scenes : null;
        var candidates = p.MineIndex.Scenes
            .Where(m => !p.TheirIndex.Has(m.Name) && ItemRefs(m.Source).Count > 0
                && (cameOver is null || !string.IsNullOrEmpty(LedgerItem(cameOver, m.Name)?.SavedHash)))
            .ToList();
        var used = new HashSet<Entry>(ReferenceEqualityComparer.Instance);
        foreach (var theirs in incoming)
        {
            var match = candidates.FirstOrDefault(m => !used.Contains(m) && hashes.Get(m) == hashes.Get(theirs));
            if (match is not null)
            {
                used.Add(match);
                renames[theirs.Name] = (match, true);
            }
        }

        foreach (var theirs in incoming)
        {
            if (renames.ContainsKey(theirs.Name))
            {
                continue;
            }

            var key = SourcesKeyOf(theirs.Source);
            var match = candidates.FirstOrDefault(m => !used.Contains(m) && SourcesKeyOf(m.Source) == key);
            if (match is not null)
            {
                used.Add(match);
                renames[theirs.Name] = (match, false);
            }
        }

        return renames;
    }

    private static string SourcesKeyOf(JsonObject scene) => string.Join("\u0001", ItemRefs(scene).Order(StringComparer.Ordinal));

    private static string ScenePreview(Prepared p, Entry scene, bool theirsFirst)
    {
        var refs = ItemRefs(scene.Source).Distinct(StringComparer.Ordinal).ToList();
        var text = new StringBuilder();
        if (refs.Count == 0)
        {
            text.Append("Empty scene.");
        }
        else
        {
            text.Append("Inside: ");
            text.Append(string.Join(", ", refs.Take(MaxPreviewItems).Select(r => $"“{r}” ({FriendlyKind(Lookup(p, r, theirsFirst))})")));
            if (refs.Count > MaxPreviewItems)
            {
                text.Append(" and ").Append((refs.Count - MaxPreviewItems).ToString(CultureInfo.InvariantCulture)).Append(" more");
            }

            text.Append('.');
        }

        if (theirsFirst)
        {
            var noteKeys = new List<string> { scene.Name };
            noteKeys.AddRange(refs.Where(r => p.TheirIndex.Find(r, Category.Group) is not null));
            foreach (var note in noteKeys.SelectMany(k => p.Notes.GetValueOrDefault(k) ?? []).Distinct(StringComparer.Ordinal))
            {
                text.Append(' ').Append(note);
            }
        }

        return text.ToString();
    }

    private static Entry? Lookup(Prepared p, string name, bool theirsFirst)
    {
        var first = theirsFirst ? p.TheirIndex : p.MineIndex;
        var second = theirsFirst ? p.MineIndex : p.TheirIndex;
        return first.ByName.GetValueOrDefault(name) ?? second.ByName.GetValueOrDefault(name);
    }

    private static string SourcePreview(Entry entry, Dictionary<string, List<string>> users)
    {
        var kind = Capitalize(FriendlyKind(entry));
        var usedIn = users.GetValueOrDefault(entry.Name);
        if (usedIn is not { Count: > 0 })
        {
            return kind + ", not used in any scene.";
        }

        var shown = usedIn.Take(MaxUsedIn).Select(n => $"“{n}”").ToList();
        var more = usedIn.Count - shown.Count;
        var list = more > 0
            ? string.Join(", ", shown) + " and " + more.ToString(CultureInfo.InvariantCulture) + " more"
            : shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[^1];
        return kind + ", used in " + list + ".";
    }

    // Plain words for what something is. Never a web address.
    private static string FriendlyKind(Entry? entry)
    {
        if (entry is null)
        {
            return "missing";
        }

        if (entry.Category is Category.Scene or Category.Group)
        {
            return entry.Category == Category.Scene ? "scene" : "group";
        }

        var kind = Unversioned(KindOf(entry.Source));
        return kind switch
        {
            "dshow_input" => "camera or capture card",
            "wasapi_input_capture" => "microphone",
            "wasapi_output_capture" => "desktop sound",
            "wasapi_process_output_capture" => "app sound",
            "browser_source" => WebPageKind(entry.Source["settings"] as JsonObject),
            "text_gdiplus" or "text_ft2_source" => "text",
            "image_source" => "picture",
            "ffmpeg_source" => "media file",
            "vlc_source" => "playlist",
            "color_source" => "colour block",
            "game_capture" => "game capture",
            "window_capture" => "window capture",
            "monitor_capture" => "screen capture",
            "slideshow" => "slideshow",
            "" => "source",
            _ => kind.Replace('_', ' '),
        };
    }

    private static string WebPageKind(JsonObject? settings)
    {
        var label = !GetBool(settings?["is_local_file"], false) && NonEmpty(Text(settings?["url"])) is { } url && WebAddressSecrets.IsPrivateUrl(url)
            ? WebAddressSecrets.LabelForUrl(url)
            : NonEmpty(Text(settings?["ss_url_label"])) ?? "web page";
        return label.StartsWith("Private ", StringComparison.Ordinal) ? char.ToLowerInvariant(label[0]) + label[1..] : label;
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
