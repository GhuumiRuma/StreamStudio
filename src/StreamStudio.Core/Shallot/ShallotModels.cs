using StreamStudio.Core.Recording;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Shallot;

/// <summary>The editorial job of one item in a news rundown.</summary>
public enum ShallotSegmentKind
{
    Open,
    TopStory,
    Report,
    Guest,
    Weather,
    Sports,
    Break,
    Close,
}

public enum ShallotMode
{
    Record,
    Live,
}

/// <summary>One cueable news segment. Scripts and recording paths stay private to ShallotStudio.</summary>
public sealed class ShallotRundownItem
{
    public string Id { get; set; } = StudioIds.New();
    public ShallotSegmentKind Kind { get; set; } = ShallotSegmentKind.Report;
    public string Slug { get; set; } = "New story";
    public string Headline { get; set; } = "Your headline";
    public string Presenter { get; set; } = "Anchor";
    public string Role { get; set; } = "Anchor desk";
    public string? Location { get; set; }
    public int DurationSeconds { get; set; } = 60;
    public string? SceneName { get; set; }
    public string Script { get; set; } = "";
    public string? RecordingPath { get; set; }
    public bool Refined { get; set; }
}

public sealed class ShallotGraphics
{
    public string NetworkBug { get; set; } = "SHALLOT";
    public string TickerLabel { get; set; } = "HEADLINES";
    public List<string> TickerLines { get; set; } = ["Sample headline — replace before taking", "Second sample update"];
    public double TickerSpeed { get; set; } = 120;
    public bool UseNetworkBug { get; set; } = true;
    public bool UseLowerThird { get; set; } = true;
    public bool UseTicker { get; set; }

    /// <summary>Ids of the Stream Studio text items ShallotStudio manages.</summary>
    public string? NetworkBugTextId { get; set; }
    public string? LowerThirdTextId { get; set; }
    public string? TickerTextId { get; set; }
}

public sealed class ShallotPrompter
{
    public double FontSize { get; set; } = 46;
    public double ScrollSpeed { get; set; } = 42;
    public bool Mirrored { get; set; }
    public bool HighContrast { get; set; } = true;
}

/// <summary>Private newsroom state. It is deliberately separate from <see cref="StudioState"/> so it is never sent to the overlay.</summary>
public sealed class ShallotState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string BroadcastName { get; set; } = "Today's broadcast";
    public ShallotMode Mode { get; set; } = ShallotMode.Record;
    public List<ShallotRundownItem> Rundown { get; set; } = [];
    public string? SelectedRundownId { get; set; }
    public string? OnAirRundownId { get; set; }
    public string? RecordingRundownId { get; set; }
    public string? RecordingFilePath { get; set; }
    public string TransitionName { get; set; } = "Fade";
    public int TransitionDurationMs { get; set; } = 400;
    public ShallotGraphics Graphics { get; set; } = new();
    public ShallotPrompter Prompter { get; set; } = new();

    public ShallotRundownItem? Selected =>
        Rundown.FirstOrDefault(item => item.Id == SelectedRundownId) ?? Rundown.FirstOrDefault();

    public ShallotRundownItem? OnAir =>
        Rundown.FirstOrDefault(item => item.Id == OnAirRundownId);

    public static ShallotState CreateDefault()
    {
        var rundown = new List<ShallotRundownItem>
        {
            new()
            {
                Kind = ShallotSegmentKind.Open,
                Slug = "Open",
                Headline = "Welcome to the news",
                Presenter = "Anchor",
                Role = "Studio desk",
                DurationSeconds = 20,
                Script = "Good evening. Welcome to the broadcast. Set the tone, name the top story, and tell viewers what is coming up.",
            },
            new()
            {
                Kind = ShallotSegmentKind.TopStory,
                Slug = "Top story",
                Headline = "Your lead story",
                Presenter = "Anchor",
                Role = "Lead story",
                DurationSeconds = 90,
                Script = "Start with the newest fact. Explain why it matters, add the essential context, and end with what happens next.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Report,
                Slug = "In focus",
                Headline = "Your second story",
                Presenter = "Reporter",
                Role = "Field report",
                Location = "On location",
                DurationSeconds = 75,
                Script = "Introduce the scene, explain what the pictures show, and finish with a clear fact or next step.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Weather,
                Slug = "Weather",
                Headline = "The forecast",
                Presenter = "Weather desk",
                Role = "Forecast",
                DurationSeconds = 45,
                Script = "Lead with the change viewers will notice first, then give the short-range outlook and the next useful update.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Close,
                Slug = "Close",
                Headline = "Thanks for watching",
                Presenter = "Anchor",
                Role = "Studio desk",
                DurationSeconds = 20,
                Script = "Recap the most useful point, tell viewers where to find the next update, and sign off.",
            },
        };

        return new ShallotState
        {
            Rundown = rundown,
            SelectedRundownId = rundown[0].Id,
        };
    }
}

public static class ShallotRecordingAssociation
{
    public static bool TryBind(ShallotState state, string rundownId, OfflineRecordingStatus status)
    {
        if (!status.Active
            || status.FilePath is not { Length: > 0 } path
            || state.Rundown.All(item => item.Id != rundownId))
        {
            return false;
        }

        state.RecordingRundownId = rundownId;
        state.RecordingFilePath = path;
        return true;
    }

    public static bool TryReconcile(ShallotState state, OfflineRecordingStatus status, bool fileExists)
    {
        if (!fileExists
            || status.Active
            || status.FilePath is not { } path
            || state.RecordingFilePath is not { } expectedPath
            || !string.Equals(path, expectedPath, StringComparison.Ordinal)
            || state.RecordingRundownId is not { } id
            || state.Rundown.FirstOrDefault(item => item.Id == id) is not { } item)
        {
            return false;
        }

        item.RecordingPath = path;
        item.Refined = false;
        state.RecordingRundownId = null;
        state.RecordingFilePath = null;
        return true;
    }
}
