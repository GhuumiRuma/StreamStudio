using System.Text.Json.Nodes;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Shallot;

namespace StreamStudio.Core.History;

/// <summary>
/// What News records for undo. Edits are found by comparing the private newsroom state before and after. History words hold
/// only story, script and edition names plus plain field names: script bodies and take paths stay in memory and shallot.json.
/// </summary>
internal static class ShallotChanges
{
    public const string Area = HistoryAreas.Shallot;

    /// <summary>
    /// Only what she edits is recorded. What's on air, which story is picked, the recording in progress, the ids of the text
    /// items News manages and the theme each last took on, the one-time move to The Glomerulus and a finished take's path
    /// are bookkeeping that follows live controls, so they stay out. The root rundown and broadcast name are projections
    /// of the active edition; history records the edition itself so a later picker switch cannot retarget replay.
    /// </summary>
    public static bool IsRecorded(IReadOnlyList<string> path)
    {
        if (path.Count == 0) return false;
        switch (path[0])
        {
            case "mode":
            case "transitionName":
            case "transitionDurationMs":
            case "activeEditionId":
            case "prompter":
                return true;
            case "graphics":
                return path.Count < 2 || !IsGraphicsBookkeeping(path[1]);
            case "scripts":
                return path.Count < 3 || !string.Equals(path[2], "lastTouchedAt", StringComparison.Ordinal);
            case "rundownTypes":
                return path.Count < 3 || string.Equals(path[2], "name", StringComparison.Ordinal);
            case "editions":
                return path.Count < 3
                    || string.Equals(path[2], "name", StringComparison.Ordinal)
                    || (string.Equals(path[2], "rundown", StringComparison.Ordinal)
                        && (path.Count < 5 || !string.Equals(path[4], "recordingPath", StringComparison.Ordinal)));
            default:
                return false;
        }
    }

    private static bool IsGraphicsBookkeeping(string field) =>
        field.EndsWith("TextId", StringComparison.Ordinal)
        || field.EndsWith("StyledWith", StringComparison.Ordinal)
        || string.Equals(field, "glomerulusApplied", StringComparison.Ordinal);

    /// <summary>One step per field: typing in a box or dragging a slider keeps replacing the same step.</summary>
    public static string? MergeKeyFor(IReadOnlyList<PropertyChange> changes) =>
        changes is [{ Kind: PropertyChangeKind.Value } only] ? "shallot:" + string.Join('/', only.Path) : null;

    public static string Describe(ShallotState after, IReadOnlyList<PropertyChange> changes)
    {
        if (changes.FirstOrDefault(IsEditionChange) is { } editionChange)
        {
            var name = NodeText(editionChange.After, "name") ?? NodeText(editionChange.Before, "name") ?? "edition";
            return editionChange.Kind switch
            {
                PropertyChangeKind.ItemAdded => HistoryWords.AddedEdition(name),
                PropertyChangeKind.ItemRemoved => HistoryWords.RemovedEdition(name),
                _ => HistoryWords.ChangedEdition(name),
            };
        }
        if (changes.FirstOrDefault(IsScriptChange) is { } scriptChange)
        {
            var id = scriptChange.Path.Skip(1).FirstOrDefault(step => step.StartsWith('#'))?[1..] ?? scriptChange.Id;
            var script = after.Scripts.FirstOrDefault(item => item.Id == id);
            var name = script?.Name
                ?? NodeText(scriptChange.After, "name")
                ?? NodeText(scriptChange.Before, "name")
                ?? "script";
            var direct = scriptChange.Path.Count <= 2;
            return scriptChange.Kind switch
            {
                PropertyChangeKind.ItemAdded when direct => HistoryWords.AddedScript(name),
                PropertyChangeKind.ItemRemoved when direct => HistoryWords.RemovedScript(name),
                PropertyChangeKind.ItemAdded or PropertyChangeKind.ItemRemoved => HistoryWords.EditedScriptFile(name),
                _ => scriptChange.Path.Contains("name", StringComparer.Ordinal)
                    ? HistoryWords.RenamedScript(name)
                    : HistoryWords.EditedScriptFile(name),
            };
        }
        if (changes.FirstOrDefault(change => change.Path.FirstOrDefault() == "rundownTypes") is { } typeChange)
        {
            var name = NodeText(typeChange.After, "name") ?? NodeText(typeChange.Before, "name") ?? "rundown type";
            return typeChange.Kind switch
            {
                PropertyChangeKind.ItemAdded => HistoryWords.AddedRundownType(name),
                PropertyChangeKind.ItemRemoved => HistoryWords.RemovedRundownType(name),
                _ => HistoryWords.RenamedRundownType(name),
            };
        }
        if (changes.FirstOrDefault(c => c.Kind == PropertyChangeKind.ItemAdded) is { } added) return HistoryWords.AddedStory(Slug(added.After));
        if (changes.FirstOrDefault(c => c.Kind == PropertyChangeKind.ItemRemoved) is { } removed) return HistoryWords.RemovedFromRundown(Slug(removed.Before));
        if (changes.FirstOrDefault(c => c.Kind == PropertyChangeKind.Order) is { } order) return DescribeMove(after, order);
        if (changes.Count == 1) return DescribeField(after, changes[0]);

        var stories = changes.Select(change => (Change: change, Id: StoryId(change.Path)))
            .Where(item => item.Id is not null)
            .ToList();
        if (stories.Select(item => item.Id).Distinct().ToList() is [{ } one]
            && TryRundown(after, stories[0].Change.Path, out var rundown, out _)
            && rundown.FirstOrDefault(item => item.Id == one) is { } story)
        {
            return HistoryWords.ChangedStory(CleanSlug(story.Slug));
        }
        return HistoryWords.ChangedShallot;
    }

    private static string DescribeMove(ShallotState after, PropertyChange order)
    {
        if (!TryRundown(after, order.Path, out var rundown, out var id)) return HistoryWords.ReorderedRundown;
        if (id is not null)
        {
            var was = order.OrderBefore.ToList().IndexOf(id);
            var now = order.OrderAfter.ToList().IndexOf(id);
            if (was >= 0 && now >= 0 && was != now && rundown.FirstOrDefault(i => i.Id == id) is { } item)
            {
                return HistoryWords.MovedStory(CleanSlug(item.Slug), up: now < was);
            }
        }

        return HistoryWords.ReorderedRundown;
    }

    private static string DescribeField(ShallotState after, PropertyChange change)
    {
        switch (change.Path)
        {
            case ["broadcastName"]: return HistoryWords.RenamedBroadcast;
            case ["mode"]: return HistoryWords.SwitchedDesk(after.Mode == ShallotMode.Live);
            case ["transitionName"]: return HistoryWords.ChangedTransition;
            case ["transitionDurationMs"]: return HistoryWords.ChangedTransitionLength;
            case ["graphics", "useNetworkBug"]: return HistoryWords.NetworkBugSwitch(after.Graphics.UseNetworkBug);
            case ["graphics", "useLowerThird"]: return HistoryWords.LowerThirdSwitch(after.Graphics.UseLowerThird);
            case ["graphics", "useTicker"]: return HistoryWords.TickerSwitch(after.Graphics.UseTicker);
            case ["graphics", "networkBug"]: return HistoryWords.ChangedNetworkBugText;
            case ["graphics", "slogan"]: return HistoryWords.ChangedSlogan;
            case ["graphics", "theme"]: return HistoryWords.ChangedNewsTheme;
            case ["graphics", "tickerLabel"]: return HistoryWords.ChangedTickerLabel;
            case ["graphics", "tickerSpeed"]: return HistoryWords.ChangedTickerSpeed;
            case ["graphics", "tickerLines"]: return HistoryWords.ChangedTickerHeadlines;
            case ["prompter", "scrollSpeed"]: return HistoryWords.ChangedPrompterSpeed;
            case ["prompter", "fontSize"]: return HistoryWords.ChangedPrompterSize;
            case ["prompter", "mirrored"]: return HistoryWords.PrompterMirrorSwitch(after.Prompter.Mirrored);
            case ["prompter", "highContrast"]: return HistoryWords.PrompterContrastSwitch(after.Prompter.HighContrast);
            case ["editions", _, "name"]: return HistoryWords.RenamedBroadcast;
        }

        if (TryStoryField(after, change.Path, out var rundown, out var id, out var field))
        {
            var item = rundown.FirstOrDefault(i => i.Id == id);
            var slug = CleanSlug(item?.Slug);
            return field switch
            {
                "slug" => HistoryWords.RenamedStory(CleanSlug(change.Before is JsonValue v && v.TryGetValue<string>(out var old) ? old : null), slug),
                "script" => HistoryWords.EditedScript(slug),
                "refined" => HistoryWords.MarkedRefined(slug, item?.Refined ?? true),
                _ => HistoryWords.ChangedStoryField(StoryFieldName(field), slug),
            };
        }

        switch (change.Path)
        {
            case ["scripts", { } step, ..] when step.StartsWith('#'):
            {
                var script = after.Scripts.FirstOrDefault(i => i.Id == step[1..]);
                return HistoryWords.EditedScriptFile(CleanName(script?.Name));
            }
            case ["rundownTypes", { } step, "name"] when step.StartsWith('#'):
            {
                var type = after.RundownTypes.FirstOrDefault(i => i.Id == step[1..]);
                return HistoryWords.RenamedRundownType(CleanName(type?.Name));
            }
            default: return HistoryWords.ChangedShallot;
        }
    }

    private static bool IsScriptChange(PropertyChange change) =>
        change.Path.FirstOrDefault() == "scripts";

    private static bool IsEditionChange(PropertyChange change) =>
        change.Path is ["editions"]
        && change.Kind is PropertyChangeKind.ItemAdded or PropertyChangeKind.ItemRemoved;

    private static bool TryRundown(ShallotState state, IReadOnlyList<string> path,
        out IReadOnlyList<ShallotRundownItem> rundown, out string? selectedId)
    {
        if (path.FirstOrDefault() == "rundown")
        {
            rundown = state.Rundown;
            selectedId = state.SelectedRundownId;
            return true;
        }

        if (path.Count >= 3
            && path[0] == "editions"
            && path[1].StartsWith('#')
            && path[2] == "rundown"
            && state.Editions.FirstOrDefault(edition => edition.Id == path[1][1..]) is { } owner)
        {
            rundown = owner.Rundown;
            selectedId = owner.SelectedRundownId;
            return true;
        }

        rundown = [];
        selectedId = null;
        return false;
    }

    private static bool TryStoryField(ShallotState state, IReadOnlyList<string> path,
        out IReadOnlyList<ShallotRundownItem> rundown, out string id, out string field)
    {
        id = "";
        field = "";
        if (!TryRundown(state, path, out rundown, out _)) return false;

        var rundownAt = path[0] == "rundown" ? 0 : 2;
        if (path.Count != rundownAt + 3 || !path[rundownAt + 1].StartsWith('#')) return false;
        id = path[rundownAt + 1][1..];
        field = path[rundownAt + 2];
        return true;
    }

    private static string? StoryId(IReadOnlyList<string> path)
    {
        var rundownAt = path.FirstOrDefault() == "rundown" ? 0
            : path.Count >= 3 && path[0] == "editions" && path[2] == "rundown" ? 2
            : -1;
        return rundownAt >= 0 && path.Count > rundownAt + 1 && path[rundownAt + 1].StartsWith('#')
            ? path[rundownAt + 1][1..]
            : null;
    }

    private static string StoryFieldName(string field) => field switch
    {
        "kind" => "kind",
        "headline" => "headline",
        "presenter" => "presenter",
        "role" => "role",
        "location" => "location",
        "durationSeconds" => "length",
        "sceneName" => "scene",
        "scriptId" => "script",
        "rundownTypeId" => "rundown type",
        _ => "details",
    };

    private static string Slug(JsonNode? story) =>
        CleanSlug((story as JsonObject)?["slug"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null);

    private static string CleanSlug(string? slug) => string.IsNullOrWhiteSpace(slug) ? "New story" : slug.Trim();
    private static string CleanName(string? name) => string.IsNullOrWhiteSpace(name) ? "script" : name.Trim();
    private static string? NodeText(JsonNode? node, string field) =>
        (node as JsonObject)?[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// After undo or redo, picks the story that came back, or the one that took the place of one that went, so the page
    /// never sits on a story that isn't there.
    /// </summary>
    public static void SelectAfterReplay(ShallotState state, IReadOnlyList<PropertyChange> changes, bool undo)
    {
        ShallotEditionEdits.SynchronizeActiveView(state);

        var back = changes.LastOrDefault(c => c.Id is not null
            && (c.Kind == PropertyChangeKind.ItemAdded && !undo || c.Kind == PropertyChangeKind.ItemRemoved && undo));
        if (back?.Id is { } id
            && TryRundown(state, back.Path, out var rundown, out _)
            && rundown.Any(i => i.Id == id))
        {
            SelectStory(state, back.Path, id);
            return;
        }

        var gone = changes.FirstOrDefault(c => c.Id is not null
            && (c.Kind == PropertyChangeKind.ItemRemoved && !undo || c.Kind == PropertyChangeKind.ItemAdded && undo));
        if (gone is not null
            && TryRundown(state, gone.Path, out rundown, out var selectedId)
            && rundown.Count > 0
            && rundown.All(i => i.Id != selectedId))
        {
            SelectStory(state, gone.Path, rundown[Math.Clamp(gone.Index, 0, rundown.Count - 1)].Id);
        }

        state.SelectedScriptId = state.Scripts.Any(script => script.Id == state.SelectedScriptId)
            ? state.SelectedScriptId
            : ShallotScriptEdits.MostRecent(state.Scripts)?.Id;
        if (changes.Any(change => change.Path.FirstOrDefault() == "activeEditionId"))
        {
            state.SelectedRundownId = state.Editions.FirstOrDefault(edition => edition.Id == state.ActiveEditionId)?.SelectedRundownId;
        }
    }

    private static void SelectStory(ShallotState state, IReadOnlyList<string> path, string id)
    {
        if (path.FirstOrDefault() == "rundown")
        {
            state.SelectedRundownId = id;
            return;
        }

        if (path.Count >= 3
            && path[0] == "editions"
            && path[1].StartsWith('#')
            && state.Editions.FirstOrDefault(edition => edition.Id == path[1][1..]) is { } owner)
        {
            owner.SelectedRundownId = id;
            if (owner.Id == state.ActiveEditionId) state.SelectedRundownId = id;
        }
    }
}
