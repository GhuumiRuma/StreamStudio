using System.Text.Json.Nodes;
using ChoiceKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChoiceKind;

namespace StreamStudio.Core.Engine.Import.Reimport;

internal static partial class SceneImportComparer
{
    /// <summary>
    /// Stream Studio's scenes with her choices applied. Anything she didn't pick stays exactly as it was. The result has
    /// web addresses in plain text; the caller protects it before saving.
    /// </summary>
    public static JsonObject ApplyChoices(JsonObject currentCollection, SceneImportPlan plan, IReadOnlyDictionary<string, ChoiceKind> choices)
    {
        var origin = plan.Origin;
        var p = Prepare(currentCollection, plan.IncomingCollection, origin);
        var result = p.Mine;
        var chosen = plan.Changes
            .Select(change => (Change: change, Choice: ChoiceFor(change, choices)))
            .Where(c => c.Choice != ChoiceKind.KeepMine)
            .ToList();
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        var added = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        var roots = new List<JsonObject>();
        var addedScenes = new List<(string ResultName, string IncomingName)>();

        KeepBothOnSources(chosen, p, origin, reserved);
        UseTheirSources(chosen, p, result, roots);
        p.RebuildMine();
        UseTheirChannels(chosen, p, result, origin, reserved, added);

        var resultNames = new HashSet<string>(p.MineIndex.ByName.Keys, StringComparer.Ordinal);
        var sources = EnsureArray(result, SourcesKey);
        var tikTokFromThem = new HashSet<string>(StringComparer.Ordinal);
        var replacedScenes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (change, choice) in chosen)
        {
            if (choice == ChoiceKind.UseTheirs && TryName(change.Id, TikTokPrefix, out var sceneName))
            {
                tikTokFromThem.Add(sceneName);
            }
        }

        ApplyScenes(chosen, p, result, origin, reserved, added, roots, addedScenes, resultNames, sources, tikTokFromThem, replacedScenes);

        foreach (var (change, choice) in chosen)
        {
            if (choice == ChoiceKind.RemoveMine && TryName(change.Id, RemovedScenePrefix, out var name))
            {
                RemoveScene(result, name);
            }
        }

        if (tikTokFromThem.Count > 0)
        {
            var now = NameIndex.Build(result);
            foreach (var name in tikTokFromThem)
            {
                if (!replacedScenes.Contains(name)
                    && now.Find(name, Category.Scene) is { } mine
                    && p.TheirIndex.Find(name, Category.Scene) is { } theirs)
                {
                    UseTheirTikTokLayout(mine.Source, theirs.Source);
                }
            }
        }

        BringAlongWhatTheyShow(p, result, roots, added, addedScenes);
        AddToSceneOrder(p, result, addedScenes);
        TidyUuids(result, added);
        return result;
    }

    /// <summary>Keep both on a source: the incoming one takes the app's suffix, so the scenes that come over use that copy.</summary>
    private static void KeepBothOnSources(List<(SceneImportChange Change, ChoiceKind Choice)> chosen, Prepared p, SceneImportOrigin origin, HashSet<string> reserved)
    {
        foreach (var (change, choice) in chosen)
        {
            if (choice == ChoiceKind.KeepBoth && TryName(change.Id, SourcePrefix, out var name)
                && p.TheirIndex.ByName.GetValueOrDefault(name) is { Category: Category.Group or Category.Input } theirs)
            {
                var newName = UniqueName(name + origin.Suffix, p.MineIndex.ByName.Keys.Concat(p.TheirIndex.ByName.Keys).Concat(reserved));
                reserved.Add(newName);
                Rename(p, theirs, newName);
                p.RebuildTheirs();
            }
        }
    }

    /// <summary>Sources she chose to replace with the incoming version.</summary>
    private static void UseTheirSources(List<(SceneImportChange Change, ChoiceKind Choice)> chosen, Prepared p, JsonObject result, List<JsonObject> roots)
    {
        foreach (var (change, choice) in chosen)
        {
            if (choice == ChoiceKind.UseTheirs && TryName(change.Id, SourcePrefix, out var name)
                && p.TheirIndex.ByName.GetValueOrDefault(name) is { Category: Category.Group or Category.Input } theirs
                && p.MineIndex.Find(name, theirs.Category) is { } mine)
            {
                var clone = CloneKeepingIdentity(theirs.Source, mine.Source);
                if (Replace(result, mine, clone) && theirs.Category == Category.Group)
                {
                    roots.Add(clone);
                }
            }
        }
    }

    /// <summary>Shared audio channels she chose to replace with the incoming version.</summary>
    private static void UseTheirChannels(List<(SceneImportChange Change, ChoiceKind Choice)> chosen, Prepared p, JsonObject result, SceneImportOrigin origin, HashSet<string> reserved, HashSet<JsonObject> added)
    {
        foreach (var (change, choice) in chosen)
        {
            if (choice != ChoiceKind.UseTheirs || !TryName(change.Id, ChannelPrefix, out var key)
                || !p.TheirIndex.Channels.TryGetValue(key, out var theirs))
            {
                continue;
            }

            var mine = p.MineIndex.Channels.GetValueOrDefault(key);
            var clone = CloneKeepingIdentity(theirs.Source, mine?.Source);
            if (mine is null)
            {
                added.Add(clone);
            }

            if (NonEmpty(Text(clone["name"])) is { } channelName
                && p.MineIndex.ByName.GetValueOrDefault(channelName) is { } owner
                && !ReferenceEquals(owner.Source, mine?.Source))
            {
                var newName = UniqueName(channelName + origin.Suffix, p.MineIndex.ByName.Keys.Concat(p.TheirIndex.ByName.Keys).Concat(reserved));
                reserved.Add(newName);
                clone["name"] = newName;
            }

            result[key] = clone;
            p.RebuildMine();
        }
    }

    /// <summary>New, renamed and changed scenes, as she chose.</summary>
    private static void ApplyScenes(List<(SceneImportChange Change, ChoiceKind Choice)> chosen, Prepared p, JsonObject result, SceneImportOrigin origin, HashSet<string> reserved, HashSet<JsonObject> added, List<JsonObject> roots, List<(string ResultName, string IncomingName)> addedScenes, HashSet<string> resultNames, JsonArray sources, HashSet<string> tikTokFromThem, HashSet<string> replacedScenes)
    {
        void AddScene(JsonObject clone, string resultName, string incomingName)
        {
            sources.Add(clone);
            resultNames.Add(resultName);
            added.Add(clone);
            roots.Add(clone);
            addedScenes.Add((resultName, incomingName));
        }

        foreach (var (change, choice) in chosen)
        {
            var isNew = TryName(change.Id, NewScenePrefix, out var newSceneName);
            var isRename = TryName(change.Id, RenameScenePrefix, out var renamedSceneName);
            var isChanged = TryName(change.Id, ScenePrefix, out var changedSceneName);
            var name = isNew ? newSceneName : isRename ? renamedSceneName : changedSceneName;
            if (!(isNew || isRename || isChanged) || p.TheirIndex.Find(name, Category.Scene) is not { } theirs)
            {
                continue;
            }

            if ((isNew && choice == ChoiceKind.UseTheirs) || (isRename && choice == ChoiceKind.KeepBoth))
            {
                if (!resultNames.Contains(name) && !reserved.Contains(name))
                {
                    AddScene((JsonObject)theirs.Source.DeepClone(), name, name);
                }
            }
            else if (isChanged && choice == ChoiceKind.UseTheirs)
            {
                if (p.MineIndex.Find(name, Category.Scene) is { } mine)
                {
                    var clone = CloneKeepingIdentity(theirs.Source, mine.Source);
                    if (!tikTokFromThem.Contains(name))
                    {
                        KeepMyTikTokLayout(clone, mine.Source);
                    }

                    if (Replace(result, mine, clone))
                    {
                        roots.Add(clone);
                        replacedScenes.Add(name);
                    }
                }
            }
            else if (isChanged && choice == ChoiceKind.KeepBoth)
            {
                var copyName = UniqueName(name + origin.Suffix, resultNames.Concat(p.TheirIndex.ByName.Keys).Concat(reserved));
                reserved.Add(copyName);
                var clone = (JsonObject)theirs.Source.DeepClone();
                clone["name"] = copyName;
                clone.Remove("uuid");
                AddScene(clone, copyName, name);
            }
            else if (isRename && choice == ChoiceKind.RenameMine
                && change.MyName is { } myName
                && p.MineIndex.Find(myName, Category.Scene) is { } myScene
                && !resultNames.Contains(name) && !reserved.Contains(name))
            {
                myScene.Source["name"] = name;
                RewriteReferences(result, myName, name);
                resultNames.Remove(myName);
                resultNames.Add(name);
            }
        }
    }

    /// <summary>What both sides look like right after a bring-over, so the next one can tell who changed what.</summary>
    public static OriginLedger BuildLedger(SceneImportOrigin origin, JsonObject incoming, JsonObject saved)
    {
        var p = Prepare(saved, incoming, origin);
        var hashes = new HashCache();
        var ledger = new OriginLedger { DisplayName = origin.DisplayName, UpdatedAt = DateTimeOffset.UtcNow };
        foreach (var theirs in p.TheirIndex.Scenes)
        {
            var mine = p.MineIndex.Find(theirs.Name, Category.Scene);
            ledger.Scenes[theirs.Name] = new ImportLedgerItem(hashes.Get(theirs), mine is null ? string.Empty : hashes.Get(mine));
            ledger.TikTok[theirs.Name] = new ImportLedgerItem(TikTokHash(theirs.Source), mine is null ? string.Empty : TikTokHash(mine.Source));
        }

        foreach (var theirs in p.TheirIndex.Groups.Concat(p.TheirIndex.Inputs))
        {
            var mine = p.MineIndex.Find(theirs.Name, theirs.Category);
            ledger.Sources[theirs.Name] = new ImportLedgerItem(hashes.Get(theirs), mine is null ? string.Empty : hashes.Get(mine));
        }

        foreach (var (key, theirs) in p.TheirIndex.Channels)
        {
            var mine = p.MineIndex.Channels.GetValueOrDefault(key);
            ledger.Channels[key] = new ImportLedgerItem(hashes.Get(theirs), mine is null ? string.Empty : hashes.Get(mine));
        }

        return ledger;
    }

    private static bool TryName(string id, string prefix, out string name)
    {
        if (id.StartsWith(prefix, StringComparison.Ordinal))
        {
            name = id[prefix.Length..];
            return true;
        }

        name = string.Empty;
        return false;
    }

    // Everything a scene or group that came over shows, and isn't in Stream Studio yet, comes along with it.
    private static void BringAlongWhatTheyShow(Prepared p, JsonObject result, List<JsonObject> roots, HashSet<JsonObject> added, List<(string ResultName, string IncomingName)> addedScenes)
    {
        var present = new HashSet<string>(NameIndex.Build(result).ByName.Keys, StringComparer.Ordinal);
        var visited = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<JsonObject>(roots);
        while (queue.Count > 0)
        {
            var container = queue.Dequeue();
            if (!visited.Add(container))
            {
                continue;
            }

            foreach (var name in ItemRefs(container))
            {
                if (present.Contains(name) || p.TheirIndex.ByName.GetValueOrDefault(name) is not { } theirs || theirs.Category == Category.Channel)
                {
                    continue;
                }

                var clone = (JsonObject)theirs.Source.DeepClone();
                EnsureArray(result, theirs.Container == GroupsKey ? GroupsKey : SourcesKey).Add(clone);
                present.Add(name);
                added.Add(clone);
                if (theirs.Category is Category.Scene or Category.Group)
                {
                    queue.Enqueue(clone);
                }

                if (theirs.Category == Category.Scene)
                {
                    addedScenes.Add((name, name));
                }
            }
        }
    }

    // New scenes go to the end of her list, in the order the other app has them.
    private static void AddToSceneOrder(Prepared p, JsonObject result, List<(string ResultName, string IncomingName)> addedScenes)
    {
        if (result["scene_order"] is not JsonArray order || addedScenes.Count == 0)
        {
            return;
        }

        var listed = new HashSet<string>(order.OfType<JsonObject>().Select(o => Text(o["name"])).OfType<string>(), StringComparer.Ordinal);
        var incomingOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < p.TheirIndex.Scenes.Count; i++)
        {
            incomingOrder.TryAdd(p.TheirIndex.Scenes[i].Name, i);
        }

        foreach (var (resultName, _) in addedScenes.OrderBy(s => incomingOrder.TryGetValue(s.IncomingName, out var at) ? at : int.MaxValue))
        {
            if (listed.Add(resultName))
            {
                order.Add(new JsonObject { ["name"] = resultName });
            }
        }
    }

    // A copy never shares a uuid with something that's already there, and a scene item only keeps a source_uuid
    // that points at the source it names. libobs finds the source by name otherwise.
    private static void TidyUuids(JsonObject result, HashSet<JsonObject> added)
    {
        var all = AllObjects(result);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in all.Where(o => !added.Contains(o)))
        {
            if (NonEmpty(Text(obj["uuid"])) is { } uuid)
            {
                seen.Add(uuid);
            }
        }

        foreach (var obj in all.Where(added.Contains))
        {
            if (NonEmpty(Text(obj["uuid"])) is { } uuid && !seen.Add(uuid))
            {
                obj.Remove("uuid");
            }
        }

        var index = NameIndex.Build(result);
        foreach (var container in all.Where(o => Classify(o) is Category.Scene or Category.Group))
        {
            if ((container["settings"] as JsonObject)?["items"] is not JsonArray items)
            {
                continue;
            }

            foreach (var item in items.OfType<JsonObject>())
            {
                if (item["source_uuid"] is null)
                {
                    continue;
                }

                var target = ItemRef(item) is { } name ? index.ByName.GetValueOrDefault(name) : null;
                var targetUuid = target is null ? null : NonEmpty(Text(target.Source["uuid"]));
                if (targetUuid is null || Text(item["source_uuid"]) != targetUuid)
                {
                    item.Remove("source_uuid");
                }
            }
        }
    }

    // Never leaves her with no scenes. Things the scene showed stay, in case other scenes use them.
    private static void RemoveScene(JsonObject root, string name)
    {
        var index = NameIndex.Build(root);
        if (index.Find(name, Category.Scene) is not { } scene || index.Scenes.Count <= 1 || root[scene.Container] is not JsonArray array)
        {
            return;
        }

        array.Remove(scene.Source);
        if (root["scene_order"] is JsonArray order)
        {
            for (var i = order.Count - 1; i >= 0; i--)
            {
                if (order[i] is JsonObject listed && Text(listed["name"]) == name)
                {
                    order.RemoveAt(i);
                }
            }
        }

        RemoveReferences(root, name);
        var first = NameIndex.Build(root).Scenes.FirstOrDefault()?.Name;
        foreach (var key in CurrentSceneKeys)
        {
            if (Text(root[key]) != name)
            {
                continue;
            }

            if (first is null)
            {
                root.Remove(key);
            }
            else
            {
                root[key] = first;
            }
        }
    }
}

internal sealed class ImportLedger
{
    public int Version { get; set; } = 1;
    public Dictionary<string, OriginLedger> Origins { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class OriginLedger
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public Dictionary<string, ImportLedgerItem> Scenes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ImportLedgerItem> Sources { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ImportLedgerItem> Channels { get; set; } = new(StringComparer.Ordinal);

    // What TikTok viewers saw in each scene, kept apart from Scenes so ledgers from before 0.5.0 still match.
    public Dictionary<string, ImportLedgerItem> TikTok { get; set; } = new(StringComparer.Ordinal);
}

// IncomingHash: the other app's version. SavedHash: Stream Studio's version right after the bring-over, or empty if
// she skipped it.
internal sealed record ImportLedgerItem(string IncomingHash, string SavedHash);
