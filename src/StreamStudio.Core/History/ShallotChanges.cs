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
    /// are bookkeeping that follows live controls, so they stay out.
    /// </summary>
    public static bool IsRecorded(IReadOnlyList<string> path)
    {
        if (path.Count == 0) return false;
        switch (path[0])
        {
            case "broadcastName":
            case "mode":
            case "transitionName":
            case "transitionDurationMs":
            case "activeEditionId":
            case "prompter":
                return true;
            case "graphics":
                return path.Count < 2 || !IsGraphicsBookkeeping(path[1]);
            case "rundown":
                return path.Count < 3 || !string.Equals(path[2], "recordingPath", StringComparison.Ordinal);
            case "scripts":
                return path.Count < 3 || !string.Equals(path[2], "lastTouchedAt", StringComparison.Ordinal);
            case "rundownTypes":
                return path.Count < 3 || string.Equals(path[2], "name", StringComparison.Ordinal);
            case "editions":
                return path.Count < 3
                    || path.Contains("scriptId", StringComparer.Ordinal)
                    || path.Contains("script", StringComparer.Ordinal);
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

        var stories = changes.Select(c => c.Path is ["rundown", { } step, ..] && step.StartsWith('#') ? step : null).Distinct().ToList();
        if (stories is [{ } one] && after.Rundown.FirstOrDefault(i => i.Id == one[1..]) is { } item) return HistoryWords.ChangedStory(CleanSlug(item.Slug));
        return HistoryWords.ChangedShallot;
    }

    private static string DescribeMove(ShallotState after, PropertyChange order)
    {
        var id = after.SelectedRundownId;
        if (id is not null)
        {
            var was = order.OrderBefore.ToList().IndexOf(id);
            var now = order.OrderAfter.ToList().IndexOf(id);
            if (was >= 0 && now >= 0 && was != now && after.Rundown.FirstOrDefault(i => i.Id == id) is { } item)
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
            case ["rundown", { } step, { } field] when step.StartsWith('#'):
            {
                var item = after.Rundown.FirstOrDefault(i => i.Id == step[1..]);
                var slug = CleanSlug(item?.Slug);
                return field switch
                {
                    "slug" => HistoryWords.RenamedStory(CleanSlug(change.Before is JsonValue v && v.TryGetValue<string>(out var old) ? old : null), slug),
                    "script" => HistoryWords.EditedScript(slug),
                    "refined" => HistoryWords.MarkedRefined(slug, item?.Refined ?? true),
                    _ => HistoryWords.ChangedStoryField(StoryFieldName(field), slug),
                };
            }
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
        change.Path.FirstOrDefault() == "editions"
        && change.Kind is PropertyChangeKind.ItemAdded or PropertyChangeKind.ItemRemoved;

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
        var back = changes.LastOrDefault(c => c.Id is not null
            && (c.Kind == PropertyChangeKind.ItemAdded && !undo || c.Kind == PropertyChangeKind.ItemRemoved && undo));
        if (back?.Id is { } id && state.Rundown.Any(i => i.Id == id))
        {
            state.SelectedRundownId = id;
            return;
        }

        var gone = changes.FirstOrDefault(c => c.Id is not null
            && (c.Kind == PropertyChangeKind.ItemRemoved && !undo || c.Kind == PropertyChangeKind.ItemAdded && undo));
        if (gone is not null && state.Rundown.Count > 0 && state.Rundown.All(i => i.Id != state.SelectedRundownId))
        {
            state.SelectedRundownId = state.Rundown[Math.Clamp(gone.Index, 0, state.Rundown.Count - 1)].Id;
        }

        state.SelectedScriptId = state.Scripts.Any(script => script.Id == state.SelectedScriptId)
            ? state.SelectedScriptId
            : ShallotScriptEdits.MostRecent(state.Scripts)?.Id;
        if (changes.Any(change => change.Path.FirstOrDefault() == "activeEditionId"))
        {
            state.SelectedRundownId = state.Editions.FirstOrDefault(edition => edition.Id == state.ActiveEditionId)?.SelectedRundownId;
        }
    }
}
