using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.History;

internal enum PropertyChangeKind
{
    Value,
    ItemAdded,
    ItemRemoved,
    Order,
}

/// <summary>
/// One recorded change to a saved model. <see cref="Path"/> steps are property names; a step starting with "#" picks the
/// item with that id in a list (lists of things with an "id" are matched by id, so editing one item never touches another).
/// </summary>
internal sealed record PropertyChange(PropertyChangeKind Kind, IReadOnlyList<string> Path)
{
    public JsonNode? Before { get; init; }

    public JsonNode? After { get; init; }

    public bool HadBefore { get; init; }

    public bool HasAfter { get; init; }

    public string? Id { get; init; }

    public int Index { get; init; }

    public IReadOnlyList<string> OrderBefore { get; init; } = [];

    public IReadOnlyList<string> OrderAfter { get; init; } = [];
}

/// <summary>Finds what changed between two copies of a saved model, and puts those changes back or makes them again.</summary>
internal static class PropertyChanges
{
    public static List<PropertyChange> Diff<T>(T before, T after, Func<IReadOnlyList<string>, bool>? include = null)
    {
        var changes = new List<PropertyChange>();
        var a = JsonSerializer.SerializeToNode(before, StudioJson.Wire);
        var b = JsonSerializer.SerializeToNode(after, StudioJson.Wire);
        DiffNodes(a, b, [], changes);
        if (include is not null) changes.RemoveAll(c => !include(c.Path));
        return changes;
    }

    /// <summary>
    /// Undo (<paramref name="undo"/>) or redo the changes on <paramref name="current"/>. A property is only set back when it
    /// still holds the value the change left it with; anything else changed since is left alone and counted in
    /// <paramref name="leftAlone"/>.
    /// </summary>
    public static T Apply<T>(T current, IReadOnlyList<PropertyChange> changes, bool undo, out int leftAlone) =>
        Apply(current, changes, undo, out leftAlone, out _);

    /// <summary>
    /// As above, and <paramref name="refreshed"/> is the same list with every item this replay takes out of a list swapped
    /// for the copy it has right now, so putting it back later brings back what she made since (a take recorded, a field
    /// changed that history doesn't track), not the copy from when it was first added or removed.
    /// </summary>
    public static T Apply<T>(T current, IReadOnlyList<PropertyChange> changes, bool undo, out int leftAlone, out IReadOnlyList<PropertyChange> refreshed)
    {
        var root = JsonSerializer.SerializeToNode(current, StudioJson.Wire) ?? new JsonObject();
        leftAlone = 0;
        var swaps = new Dictionary<PropertyChange, PropertyChange>(ReferenceEqualityComparer.Instance);
        foreach (var change in undo ? UndoSequence(changes) : changes)
        {
            var copy = CopyBeingTakenOut(root, change, undo);
            if (!ApplyOne(root, change, undo)) leftAlone++;
            else if (copy is not null) swaps[change] = copy;
        }

        refreshed = [.. changes.Select(c => swaps.GetValueOrDefault(c, c))];
        return root.Deserialize<T>(StudioJson.Wire)!;
    }

    private static PropertyChange? CopyBeingTakenOut(JsonNode root, PropertyChange change, bool undo)
    {
        var removing = (change.Kind == PropertyChangeKind.ItemRemoved && !undo) || (change.Kind == PropertyChangeKind.ItemAdded && undo);
        if (!removing || Navigate(root, change.Path) is not JsonArray list) return null;
        var item = list.FirstOrDefault(n => n is JsonObject o && IdOf(o) == change.Id);
        if (item is null) return null;
        return change.Kind == PropertyChangeKind.ItemRemoved
            ? change with { Before = Clone(item) }
            : change with { After = Clone(item) };
    }

    // Newest first, except that items taken out of a list go back oldest position first, so each lands where it was.
    private static List<PropertyChange> UndoSequence(IReadOnlyList<PropertyChange> changes)
    {
        var result = new List<PropertyChange>();
        var run = new List<PropertyChange>();
        foreach (var change in changes.Reverse())
        {
            if (change.Kind == PropertyChangeKind.ItemRemoved)
            {
                run.Add(change);
                continue;
            }

            Flush();
            result.Add(change);
        }

        Flush();
        return result;

        void Flush()
        {
            run.Reverse();
            result.AddRange(run);
            run.Clear();
        }
    }

    public static IEnumerable<string> StringValues(IEnumerable<PropertyChange> changes)
    {
        foreach (var change in changes)
        {
            foreach (var node in new[] { change.Before, change.After })
            {
                foreach (var text in Strings(node)) yield return text;
            }
        }
    }

    private static IEnumerable<string> Strings(JsonNode? node)
    {
        switch (node)
        {
            case JsonValue value when value.TryGetValue<string>(out var text):
                yield return text;
                break;
            case JsonObject obj:
                foreach (var child in obj) foreach (var text in Strings(child.Value)) yield return text;
                break;
            case JsonArray array:
                foreach (var child in array) foreach (var text in Strings(child)) yield return text;
                break;
        }
    }

    private static void DiffNodes(JsonNode? a, JsonNode? b, List<string> path, List<PropertyChange> output)
    {
        if (a is JsonObject oa && b is JsonObject ob)
        {
            foreach (var key in oa.Select(p => p.Key).Union(ob.Select(p => p.Key)))
            {
                var hadA = oa.ContainsKey(key);
                var hasB = ob.ContainsKey(key);
                var child = new List<string>(path) { key };
                if (hadA && hasB)
                {
                    DiffNodes(oa[key], ob[key], child, output);
                }
                else
                {
                    output.Add(new PropertyChange(PropertyChangeKind.Value, child) { Before = Clone(oa[key]), After = Clone(ob[key]), HadBefore = hadA, HasAfter = hasB });
                }
            }

            return;
        }

        if (a is JsonArray la && b is JsonArray lb && IsIdList(la) && IsIdList(lb))
        {
            DiffLists(la, lb, path, output);
            return;
        }

        if (!JsonNode.DeepEquals(a, b))
        {
            output.Add(new PropertyChange(PropertyChangeKind.Value, [.. path]) { Before = Clone(a), After = Clone(b), HadBefore = true, HasAfter = true });
        }
    }

    private static void DiffLists(JsonArray a, JsonArray b, List<string> path, List<PropertyChange> output)
    {
        var idsA = Ids(a);
        var idsB = Ids(b);
        for (var i = 0; i < idsA.Count; i++)
        {
            if (!idsB.Contains(idsA[i]))
            {
                output.Add(new PropertyChange(PropertyChangeKind.ItemRemoved, [.. path]) { Id = idsA[i], Index = i, Before = Clone(a[i]), HadBefore = true });
            }
        }

        for (var i = 0; i < idsB.Count; i++)
        {
            if (!idsA.Contains(idsB[i]))
            {
                output.Add(new PropertyChange(PropertyChangeKind.ItemAdded, [.. path]) { Id = idsB[i], Index = i, After = Clone(b[i]), HasAfter = true });
            }
        }

        var common = idsA.Where(idsB.Contains).ToList();
        if (!common.SequenceEqual(idsB.Where(idsA.Contains)))
        {
            output.Add(new PropertyChange(PropertyChangeKind.Order, [.. path]) { OrderBefore = idsA, OrderAfter = idsB });
        }

        foreach (var id in common)
        {
            DiffNodes(a[idsA.IndexOf(id)], b[idsB.IndexOf(id)], [.. path, "#" + id], output);
        }
    }

    private static bool ApplyOne(JsonNode root, PropertyChange change, bool undo)
    {
        switch (change.Kind)
        {
            case PropertyChangeKind.Value:
            {
                var parent = Navigate(root, change.Path.Take(change.Path.Count - 1));
                if (parent is not JsonObject obj) return false;
                var key = change.Path[^1];
                var expectedPresent = undo ? change.HasAfter : change.HadBefore;
                var expected = undo ? change.After : change.Before;
                if (obj.ContainsKey(key) != expectedPresent) return false;
                if (expectedPresent && !JsonNode.DeepEquals(obj[key], expected)) return false;
                var targetPresent = undo ? change.HadBefore : change.HasAfter;
                var target = undo ? change.Before : change.After;
                if (targetPresent) obj[key] = Clone(target);
                else obj.Remove(key);
                return true;
            }

            case PropertyChangeKind.ItemAdded:
            case PropertyChangeKind.ItemRemoved:
            {
                if (Navigate(root, change.Path) is not JsonArray list) return false;
                var wantsPresent = (change.Kind == PropertyChangeKind.ItemAdded) != undo;
                var at = list.ToList().FindIndex(n => n is JsonObject o && IdOf(o) == change.Id);
                if (wantsPresent)
                {
                    if (at >= 0) return false;
                    var node = Clone(change.Kind == PropertyChangeKind.ItemAdded ? change.After : change.Before);
                    list.Insert(Math.Clamp(change.Index, 0, list.Count), node);
                    return true;
                }

                if (at < 0) return false;
                list.RemoveAt(at);
                return true;
            }

            default:
            {
                if (Navigate(root, change.Path) is not JsonArray list) return false;
                var order = undo ? change.OrderBefore : change.OrderAfter;
                var expected = undo ? change.OrderAfter : change.OrderBefore;
                var present = list.OfType<JsonObject>().Select(o => IdOf(o)).Where(id => id is not null).ToList();
                var now = present.Where(id => expected.Contains(id!)).ToList();
                if (!now.SequenceEqual(expected.Where(id => present.Contains(id)))) return false;
                var slots = new List<int>();
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonObject o && IdOf(o) is { } id && order.Contains(id)) slots.Add(i);
                }

                var wanted = slots
                    .Select(i => (JsonObject)list[i]!)
                    .OrderBy(o => order.ToList().IndexOf(IdOf(o)!))
                    .Select(o => (JsonNode)o.DeepClone())
                    .ToList();
                for (var i = 0; i < slots.Count; i++) list[slots[i]] = wanted[i];
                return true;
            }
        }
    }

    private static JsonNode? Navigate(JsonNode root, IEnumerable<string> path)
    {
        JsonNode? node = root;
        foreach (var step in path)
        {
            if (node is JsonArray list && step.StartsWith('#'))
            {
                var id = step[1..];
                node = list.FirstOrDefault(n => n is JsonObject o && IdOf(o) == id);
            }
            else if (node is JsonObject obj && obj.TryGetPropertyValue(step, out var child))
            {
                node = child;
            }
            else
            {
                return null;
            }
        }

        return node;
    }

    private static bool IsIdList(JsonArray array)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array)
        {
            if (IdOf(item) is not { Length: > 0 } id || !seen.Add(id)) return false;
        }

        return true;
    }

    private static List<string> Ids(JsonArray array) => array.Select(n => IdOf(n)!).ToList();

    // Most lists name their items "id"; sound rewards are named by the Twitch reward they belong to.
    private static string? IdOf(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        foreach (var key in new[] { "id", "rewardId" })
        {
            if (obj[key] is JsonValue v && v.TryGetValue<string>(out var id)) return id;
        }

        return null;
    }

    private static JsonNode? Clone(JsonNode? node) => node?.DeepClone();
}
