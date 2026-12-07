namespace StreamStudio.Core.Shallot;

public static class ShallotEditionEdits
{
    public static ShallotEdition Add(ShallotState state, string name)
    {
        var edition = new ShallotEdition
        {
            Name = UniqueName(name, state.Editions.Select(item => item.Name)),
        };
        state.Editions.Add(edition);
        Activate(state, edition.Id);
        return edition;
    }

    public static bool Activate(ShallotState state, string id)
    {
        var edition = state.Editions.FirstOrDefault(candidate => candidate.Id == id);
        if (edition is null) return false;

        state.ActiveEditionId = edition.Id;
        SynchronizeActiveView(state);
        state.OnAirRundownId = null;
        state.RecordingRundownId = null;
        state.RecordingFilePath = null;
        return true;
    }

    internal static bool SynchronizeActiveView(ShallotState state)
    {
        var edition = state.Editions.FirstOrDefault(candidate => candidate.Id == state.ActiveEditionId);
        if (edition is null) return false;

        state.BroadcastName = edition.Name;
        state.Rundown = StudioJson.DeepClone(edition.Rundown);
        state.SelectedRundownId = edition.SelectedRundownId;
        return true;
    }

    public static bool Remove(ShallotState state, string id)
    {
        if (state.Editions.Count <= 1) return false;
        var index = state.Editions.FindIndex(edition => edition.Id == id);
        if (index < 0) return false;

        var wasActive = state.ActiveEditionId == id;
        state.Editions.RemoveAt(index);
        if (wasActive)
        {
            Activate(state, state.Editions[Math.Clamp(index, 0, state.Editions.Count - 1)].Id);
        }

        return true;
    }

    public static string UniqueName(string preferred, IEnumerable<string> existingNames)
    {
        var baseName = string.IsNullOrWhiteSpace(preferred) ? "Untitled edition" : preferred.Trim();
        var names = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        if (names.Add(baseName)) return baseName;

        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{baseName} {suffix}";
            if (names.Add(candidate)) return candidate;
        }
    }
}

public static class ShallotScriptEdits
{
    public static ShallotScript Add(ShallotState state, DateTimeOffset touchedAt)
    {
        var script = new ShallotScript
        {
            Name = UniqueName("Untitled script", state.Scripts.Select(item => item.Name)),
            LastTouchedAt = touchedAt,
            Sections =
            [
                new ShallotScriptSection
                {
                    RundownTypeId = state.FindRundownType(ShallotRundownTypes.ReportId)?.Id
                        ?? state.RundownTypes.FirstOrDefault()?.Id
                        ?? ShallotRundownTypes.ReportId,
                },
            ],
        };
        state.Scripts.Add(script);
        state.SelectedScriptId = script.Id;
        return script;
    }

    public static void Select(ShallotState state, string id, DateTimeOffset touchedAt)
    {
        if (state.Scripts.FirstOrDefault(script => script.Id == id) is not { } script) return;
        script.LastTouchedAt = touchedAt;
        state.SelectedScriptId = script.Id;
    }

    public static bool Remove(ShallotState state, string id)
    {
        var script = state.Scripts.FirstOrDefault(candidate => candidate.Id == id);
        if (script is null) return false;

        foreach (var item in state.Rundown.Where(item => item.ScriptId == id))
        {
            item.ScriptId = null;
            item.Script = "";
        }
        foreach (var item in state.Editions
                     .SelectMany(edition => edition.Rundown)
                     .Where(item => item.ScriptId == id))
        {
            item.ScriptId = null;
            item.Script = "";
        }

        state.Scripts.Remove(script);
        state.SelectedScriptId = MostRecent(state.Scripts)?.Id;
        return true;
    }

    public static ShallotScript? MostRecent(IEnumerable<ShallotScript> scripts) =>
        scripts.OrderByDescending(script => script.LastTouchedAt).ThenBy(script => script.Name, StringComparer.Ordinal).FirstOrDefault();

    public static string UniqueName(string preferred, IEnumerable<string> existingNames)
    {
        var baseName = string.IsNullOrWhiteSpace(preferred) ? "Untitled script" : preferred.Trim();
        var names = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        if (names.Add(baseName)) return baseName;

        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{baseName} {suffix}";
            if (names.Add(candidate)) return candidate;
        }
    }
}
