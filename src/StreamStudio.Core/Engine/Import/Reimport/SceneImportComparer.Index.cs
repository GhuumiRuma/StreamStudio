using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Engine.Import.Reimport;

internal static partial class SceneImportComparer
{
    private const string SourcesKey = "sources";
    private const string GroupsKey = "groups";
    private static readonly string[] CurrentSceneKeys = ["current_scene", "current_program_scene"];

    private enum Category { Scene, Group, Input, Channel }

    private enum Verdict { Same, Different, NotChangedThere, ChangedAgain, SafeUpdate, ChangedInBoth }

    // Container is "sources", "groups" or, for the sound that's on in every scene, its channel key.
    private sealed record Entry(string Name, Category Category, JsonObject Source, string Container);

    private sealed class NameIndex
    {
        public Dictionary<string, Entry> ByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Entry> Channels { get; } = new(StringComparer.Ordinal);
        public List<Entry> Scenes { get; } = [];
        public List<Entry> Groups { get; } = [];
        public List<Entry> Inputs { get; } = [];

        public static NameIndex Build(JsonObject root)
        {
            var index = new NameIndex();
            foreach (var key in ObsImportMapper.GlobalAudioKeys)
            {
                if (root[key] is not JsonObject channel)
                {
                    continue;
                }

                var realName = Text(channel["name"]);
                var entry = new Entry(string.IsNullOrEmpty(realName) ? FallbackChannelName(key) : realName, Category.Channel, channel, key);
                index.Channels[key] = entry;
                if (!string.IsNullOrEmpty(realName))
                {
                    index.ByName.TryAdd(realName, entry);
                }
            }

            foreach (var container in new[] { SourcesKey, GroupsKey })
            {
                if (root[container] is not JsonArray array)
                {
                    continue;
                }

                foreach (var source in array.OfType<JsonObject>())
                {
                    if (NonEmpty(Text(source["name"])) is not { } name)
                    {
                        continue;
                    }

                    var entry = new Entry(name, Classify(source), source, container);
                    if (!index.ByName.TryAdd(name, entry))
                    {
                        continue;
                    }

                    (entry.Category switch
                    {
                        Category.Scene => index.Scenes,
                        Category.Group => index.Groups,
                        _ => index.Inputs,
                    }).Add(entry);
                }
            }

            if (root["scene_order"] is JsonArray order && index.Scenes.Count > 1)
            {
                var unlisted = index.Scenes.ToDictionary(e => e.Name, StringComparer.Ordinal);
                var ordered = new List<Entry>();
                foreach (var listed in order.OfType<JsonObject>())
                {
                    if (NonEmpty(Text(listed["name"])) is { } sceneName && unlisted.Remove(sceneName, out var scene))
                    {
                        ordered.Add(scene);
                    }
                }

                ordered.AddRange(index.Scenes.Where(e => unlisted.ContainsKey(e.Name)));
                index.Scenes.Clear();
                index.Scenes.AddRange(ordered);
            }

            return index;
        }

        public Entry? Find(string name, Category category) =>
            ByName.TryGetValue(name, out var entry) && entry.Category == category ? entry : null;

        public bool Has(string name) => ByName.ContainsKey(name);

        private static string FallbackChannelName(string key) => key switch
        {
            "DesktopAudioDevice1" => "Desktop Audio",
            "DesktopAudioDevice2" => "Desktop Audio 2",
            "AuxAudioDevice1" => "Mic/Aux",
            _ => "Mic/Aux " + key[^1],
        };
    }

    // Both collections, revealed and lined up so the same thing has the same name on both sides.
    private sealed class Prepared
    {
        public Prepared(JsonObject mine, JsonObject theirs)
        {
            Mine = mine;
            Theirs = theirs;
            MineIndex = NameIndex.Build(mine);
            TheirIndex = NameIndex.Build(theirs);
        }

        public JsonObject Mine { get; }
        public JsonObject Theirs { get; }
        public NameIndex MineIndex { get; private set; }
        public NameIndex TheirIndex { get; private set; }

        // Plain-words notes for a scene or group, keyed by its name on the incoming side.
        public Dictionary<string, List<string>> Notes { get; } = new(StringComparer.Ordinal);

        // Incoming things that were given another name here, and what they're called in the other app.
        public Dictionary<string, string> OriginalNames { get; } = new(StringComparer.Ordinal);

        public void RebuildMine() => MineIndex = NameIndex.Build(Mine);

        public void RebuildTheirs() => TheirIndex = NameIndex.Build(Theirs);

        public string Shown(string name) => OriginalNames.TryGetValue(name, out var original) ? original : name;

        public void Note(string container, string text)
        {
            if (!Notes.TryGetValue(container, out var list))
            {
                list = [];
                Notes[container] = list;
            }

            if (!list.Contains(text))
            {
                list.Add(text);
            }
        }
    }

    private sealed class HashCache
    {
        private readonly Dictionary<JsonObject, string> _hashes = new(ReferenceEqualityComparer.Instance);

        public string Get(Entry entry)
        {
            if (!_hashes.TryGetValue(entry.Source, out var hash))
            {
                hash = Hash(entry.Source, entry.Category);
                _hashes[entry.Source] = hash;
            }

            return hash;
        }
    }

    private static Prepared Prepare(JsonObject current, JsonObject incoming, SceneImportOrigin origin)
    {
        var mine = WebAddressSecrets.RevealCollection((JsonObject)current.DeepClone());
        var theirs = WebAddressSecrets.RevealCollection((JsonObject)incoming.DeepClone());
        var prepared = new Prepared(mine, theirs);
        SeparateClashingNames(prepared, origin);
        AliasKeptCopies(prepared, origin);
        ReuseDevices(prepared);
        return prepared;
    }

    // Names are unique across scenes, groups and sources. An incoming scene called like one of her sources
    // (or the other way round) gets the app's suffix, the same name it got last time if there was one.
    private static void SeparateClashingNames(Prepared p, SceneImportOrigin origin)
    {
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var renames = new List<(Entry Entry, string NewName)>();
        foreach (var theirs in p.TheirIndex.Scenes.Concat(p.TheirIndex.Groups).Concat(p.TheirIndex.Inputs))
        {
            if (p.MineIndex.ByName.GetValueOrDefault(theirs.Name) is not { } mine || mine.Category == theirs.Category)
            {
                continue;
            }

            var preferred = theirs.Name + origin.Suffix;
            var newName = p.MineIndex.Find(preferred, theirs.Category) is not null && !p.TheirIndex.Has(preferred) && !assigned.Contains(preferred)
                ? preferred
                : UniqueName(preferred, p.MineIndex.ByName.Keys.Concat(p.TheirIndex.ByName.Keys).Concat(assigned));
            assigned.Add(newName);
            renames.Add((theirs, newName));
        }

        foreach (var (entry, newName) in renames)
        {
            Rename(p, entry, newName);
        }

        if (renames.Count > 0)
        {
            p.RebuildTheirs();
        }
    }

    // When she kept both last time, her copy of the incoming source is called "X (OBS)". Line the incoming
    // "X" up with that copy again instead of asking about her own "X".
    private static void AliasKeptCopies(Prepared p, SceneImportOrigin origin)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var renames = new List<(Entry Entry, string NewName)>();
        foreach (var theirs in p.TheirIndex.Inputs)
        {
            if (p.MineIndex.Find(theirs.Name, Category.Input) is not { } mine)
            {
                continue;
            }

            var theirHash = Hash(theirs.Source, Category.Input);
            if (theirHash == Hash(mine.Source, Category.Input))
            {
                continue;
            }

            var theirIdentity = Identity(theirs.Source);
            var myIdentity = Identity(mine.Source);
            foreach (var candidateName in Candidates(theirs.Name + origin.Suffix))
            {
                if (taken.Contains(candidateName) || p.TheirIndex.Has(candidateName) || p.MineIndex.Find(candidateName, Category.Input) is not { } candidate)
                {
                    continue;
                }

                var sameThing = theirIdentity is not null && theirIdentity == Identity(candidate.Source) && theirIdentity != myIdentity;
                if (!sameThing && theirHash != Hash(candidate.Source, Category.Input))
                {
                    continue;
                }

                taken.Add(candidateName);
                renames.Add((theirs, candidateName));
                break;
            }
        }

        foreach (var (entry, newName) in renames)
        {
            Rename(p, entry, newName);
        }

        if (renames.Count > 0)
        {
            p.RebuildTheirs();
        }
    }

    private static IEnumerable<string> Candidates(string preferred)
    {
        yield return preferred;
        for (var i = 2; i <= 9; i++)
        {
            yield return preferred + " " + i.ToString(CultureInfo.InvariantCulture);
        }
    }

    // A camera, capture card or mic that Stream Studio already opens under another name is reused, so the
    // two copies don't fight over the device. A mic or desktop sound she already hears in every scene is
    // left out of the incoming scenes, so she doesn't hear it twice.
    private static void ReuseDevices(Prepared p)
    {
        var users = UsersByName(p.TheirIndex);
        foreach (var theirs in p.TheirIndex.Inputs)
        {
            if (p.MineIndex.Has(theirs.Name) || DeviceIdentity(theirs.Source) is not { } device)
            {
                continue;
            }

            var usedIn = users.GetValueOrDefault(theirs.Name) ?? [];
            var shown = p.Shown(theirs.Name);
            var words = DeviceWords(theirs.Source);
            var match = p.MineIndex.Inputs.FirstOrDefault(m => DeviceIdentity(m.Source) == device
                && (p.TheirIndex.ByName.GetValueOrDefault(m.Name) is not { } same || DeviceIdentity(same.Source) == device));
            if (match is not null)
            {
                RewriteReferences(p.Theirs, theirs.Name, match.Name);
                foreach (var container in usedIn)
                {
                    p.Note(container, $"Uses your “{match.Name}” for “{shown}” (same {words}).");
                }

                continue;
            }

            var channel = ObsImportMapper.GlobalAudioKeys
                .Select(key => p.MineIndex.Channels.GetValueOrDefault(key))
                .FirstOrDefault(c => c is not null && DeviceIdentity(c.Source) == device);
            if (channel is not null)
            {
                RemoveReferences(p.Theirs, theirs.Name);
                foreach (var container in usedIn)
                {
                    p.Note(container, $"Leaves out “{shown}”: Stream Studio already hears that {words} through “{channel.Name}”.");
                }
            }
        }
    }

    private static string DeviceWords(JsonObject source) => Unversioned(KindOf(source)) switch
    {
        "wasapi_input_capture" => "microphone",
        "wasapi_output_capture" => "desktop sound",
        "dshow_input" => "camera or capture card",
        _ => "device",
    };

    // Renames an incoming scene, group or source everywhere on the incoming side.
    private static void Rename(Prepared p, Entry entry, string newName)
    {
        var oldName = entry.Name;
        var original = p.OriginalNames.Remove(oldName, out var earlier) ? earlier : oldName;
        entry.Source["name"] = newName;
        entry.Source.Remove("uuid");
        RewriteReferences(p.Theirs, oldName, newName);
        p.OriginalNames[newName] = original;
        if (p.Notes.Remove(oldName, out var notes))
        {
            p.Notes[newName] = notes;
        }
    }

    private static void RewriteReferences(JsonObject root, string oldName, string newName)
    {
        foreach (var obj in AllObjects(root))
        {
            if (Classify(obj) is Category.Scene or Category.Group && (obj["settings"] as JsonObject)?["items"] is JsonArray items)
            {
                foreach (var item in items.OfType<JsonObject>())
                {
                    var rewritten = false;
                    foreach (var key in ItemRefKeys)
                    {
                        if (Text(item[key]) == oldName)
                        {
                            item[key] = newName;
                            rewritten = true;
                        }
                    }

                    if (rewritten)
                    {
                        item.Remove("source_uuid");
                    }
                }
            }

            if (obj["filters"] is JsonArray filters)
            {
                foreach (var filter in filters.OfType<JsonObject>())
                {
                    if (filter["settings"] is JsonObject settings && Text(settings["sidechain_source"]) == oldName)
                    {
                        settings["sidechain_source"] = newName;
                    }
                }
            }
        }

        if (root["scene_order"] is JsonArray order)
        {
            foreach (var listed in order.OfType<JsonObject>())
            {
                if (Text(listed["name"]) == oldName)
                {
                    listed["name"] = newName;
                }
            }
        }

        foreach (var key in CurrentSceneKeys)
        {
            if (Text(root[key]) == oldName)
            {
                root[key] = newName;
            }
        }
    }

    private static void RemoveReferences(JsonObject root, string name)
    {
        foreach (var obj in AllObjects(root))
        {
            if (Classify(obj) is not (Category.Scene or Category.Group) || (obj["settings"] as JsonObject)?["items"] is not JsonArray items)
            {
                continue;
            }

            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (items[i] is JsonObject item && ItemRefKeys.Any(key => Text(item[key]) == name))
                {
                    items.RemoveAt(i);
                }
            }
        }
    }

    private static List<JsonObject> AllObjects(JsonObject root)
    {
        var all = new List<JsonObject>();
        foreach (var key in ObsImportMapper.GlobalAudioKeys)
        {
            if (root[key] is JsonObject channel)
            {
                all.Add(channel);
            }
        }

        foreach (var container in new[] { SourcesKey, GroupsKey })
        {
            if (root[container] is JsonArray array)
            {
                all.AddRange(array.OfType<JsonObject>());
            }
        }

        return all;
    }

    // For each name, the scenes and then the groups that show it.
    private static Dictionary<string, List<string>> UsersByName(NameIndex index)
    {
        var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var container in index.Scenes.Concat(index.Groups))
        {
            foreach (var name in ItemRefs(container.Source))
            {
                if (!users.TryGetValue(name, out var list))
                {
                    list = [];
                    users[name] = list;
                }

                if (!list.Contains(container.Name))
                {
                    list.Add(container.Name);
                }
            }
        }

        return users;
    }

    private static string UniqueName(string preferred, IEnumerable<string> taken)
    {
        var names = new HashSet<string>(taken, StringComparer.Ordinal);
        if (!names.Contains(preferred))
        {
            return preferred;
        }

        for (var i = 2; ; i++)
        {
            var candidate = preferred + " " + i.ToString(CultureInfo.InvariantCulture);
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static ImportLedgerItem? LedgerItem(Dictionary<string, ImportLedgerItem>? map, string key) =>
        map is not null && map.TryGetValue(key, out var item) ? item : null;

    // mine and theirs are hashes now; last is what both sides looked like after the last bring-over.
    private static Verdict ThreeWay(string mine, string theirs, ImportLedgerItem? last)
    {
        if (mine == theirs)
        {
            return Verdict.Same;
        }

        if (last is null || string.IsNullOrEmpty(last.SavedHash))
        {
            return Verdict.Different;
        }

        if (theirs == last.IncomingHash)
        {
            return Verdict.NotChangedThere;
        }

        if (last.IncomingHash != last.SavedHash)
        {
            return Verdict.ChangedAgain;
        }

        return mine == last.SavedHash ? Verdict.SafeUpdate : Verdict.ChangedInBoth;
    }

    private static JsonArray EnsureArray(JsonObject root, string key)
    {
        if (root[key] is JsonArray existing)
        {
            return existing;
        }

        var created = new JsonArray();
        root[key] = created;
        return created;
    }

    private static bool Replace(JsonObject root, Entry entry, JsonObject replacement)
    {
        if (root[entry.Container] is not JsonArray array)
        {
            return false;
        }

        for (var i = 0; i < array.Count; i++)
        {
            if (ReferenceEquals(array[i], entry.Source))
            {
                array[i] = replacement;
                return true;
            }
        }

        return false;
    }

    // Her copy keeps its own uuid, so anything pointing at it keeps working.
    private static JsonObject CloneKeepingIdentity(JsonObject theirs, JsonObject? mine)
    {
        var clone = (JsonObject)theirs.DeepClone();
        if (mine is null)
        {
            return clone;
        }

        if (NonEmpty(Text(mine["uuid"])) is { } uuid)
        {
            clone["uuid"] = uuid;
        }
        else
        {
            clone.Remove("uuid");
        }

        return clone;
    }
}
