using System.Text.Json.Serialization;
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

public sealed class ShallotRundownType
{
    public string Id { get; set; } = StudioIds.New();
    public string Name { get; set; } = "Report";
    public bool BuiltIn { get; set; }
}

public static class ShallotRundownTypes
{
    public const string OpenId = "open";
    public const string TopStoryId = "top-story";
    public const string ReportId = "report";
    public const string GuestId = "guest";
    public const string WeatherId = "weather";
    public const string SportsId = "sports";
    public const string BreakId = "break";
    public const string CloseId = "close";

    public static List<ShallotRundownType> Defaults() =>
    [
        new() { Id = OpenId, Name = "Open", BuiltIn = true },
        new() { Id = TopStoryId, Name = "Top story", BuiltIn = true },
        new() { Id = ReportId, Name = "Report", BuiltIn = true },
        new() { Id = GuestId, Name = "Guest / interview", BuiltIn = true },
        new() { Id = WeatherId, Name = "Weather", BuiltIn = true },
        new() { Id = SportsId, Name = "Sports", BuiltIn = true },
        new() { Id = BreakId, Name = "Break", BuiltIn = true },
        new() { Id = CloseId, Name = "Close", BuiltIn = true },
    ];

    public static string IdFor(ShallotSegmentKind kind) => kind switch
    {
        ShallotSegmentKind.Open => OpenId,
        ShallotSegmentKind.TopStory => TopStoryId,
        ShallotSegmentKind.Guest => GuestId,
        ShallotSegmentKind.Weather => WeatherId,
        ShallotSegmentKind.Sports => SportsId,
        ShallotSegmentKind.Break => BreakId,
        ShallotSegmentKind.Close => CloseId,
        _ => ReportId,
    };

    public static ShallotSegmentKind KindFor(string? id) => id switch
    {
        OpenId => ShallotSegmentKind.Open,
        TopStoryId => ShallotSegmentKind.TopStory,
        GuestId => ShallotSegmentKind.Guest,
        WeatherId => ShallotSegmentKind.Weather,
        SportsId => ShallotSegmentKind.Sports,
        BreakId => ShallotSegmentKind.Break,
        CloseId => ShallotSegmentKind.Close,
        _ => ShallotSegmentKind.Report,
    };
}

public sealed class ShallotScriptSection
{
    public string Id { get; set; } = StudioIds.New();
    public string RundownTypeId { get; set; } = ShallotRundownTypes.ReportId;
    public string Text { get; set; } = "";
}

public sealed class ShallotScript
{
    public string Id { get; set; } = StudioIds.New();
    public string Name { get; set; } = "Untitled script";
    public DateTimeOffset LastTouchedAt { get; set; }
    public List<ShallotScriptSection> Sections { get; set; } = [];
}

public sealed class ShallotEdition
{
    public string Id { get; set; } = StudioIds.New();
    public string Name { get; set; } = "Today's broadcast";
    public List<ShallotRundownItem> Rundown { get; set; } = [];
    public string? SelectedRundownId { get; set; }
}

/// <summary>One cueable news segment. Scripts and recording paths stay private to News.</summary>
public sealed class ShallotRundownItem
{
    public string Id { get; set; } = StudioIds.New();
    public ShallotSegmentKind Kind { get; set; } = ShallotSegmentKind.Report;
    public string RundownTypeId { get; set; } = ShallotRundownTypes.ReportId;
    public string Slug { get; set; } = "New story";
    public string Headline { get; set; } = "Your headline";
    public string Presenter { get; set; } = "Anchor";
    public string Role { get; set; } = "Anchor desk";
    public string? Location { get; set; }
    public int DurationSeconds { get; set; } = 60;
    public string? SceneName { get; set; }
    public string Script { get; set; } = "";
    public string? ScriptId { get; set; }
    public string? RecordingPath { get; set; }
    public bool Refined { get; set; }
}

public sealed class ShallotGraphics : IJsonOnDeserializing
{
    public const string DefaultNetworkBug = "THE GLOMERULUS";
    public const string DefaultSlogan = "Your filter to the TRUTH";
    public const string DefaultTickerLabel = "TRUTH ALERT";

    /// <summary>The sample network name and ticker saved before The Glomerulus.</summary>
    internal const string LegacyNetworkBug = "SHALLOT";
    internal const string LegacyTickerLabel = "HEADLINES";
    internal static readonly string[] LegacyTickerLines = ["Sample headline — replace before taking", "Second sample update"];

    public string NetworkBug { get; set; } = DefaultNetworkBug;

    /// <summary>The network's slogan. It follows the label at the start of the ticker; empty leaves it out.</summary>
    public string Slogan { get; set; } = DefaultSlogan;
    public string TickerLabel { get; set; } = DefaultTickerLabel;
    public List<string> TickerLines { get; set; } = DefaultTickerLines();
    public double TickerSpeed { get; set; } = 120;
    public bool UseNetworkBug { get; set; } = true;
    public bool UseLowerThird { get; set; } = true;
    public bool UseTicker { get; set; }

    /// <summary>The look of the News page and of the bug, lower third and ticker: an id from <see cref="ShallotThemes"/>.</summary>
    public string Theme { get; set; } = ShallotThemes.GlomerulusId;

    /// <summary>
    /// A save from before The Glomerulus was brought over: the old sample name (and the old sample ticker, if she never
    /// changed it) became The Glomerulus's, while a network she had named herself kept its name and its classic look, with
    /// no slogan. It happens once, so what she types or picks afterwards is never changed. A show made since starts with it
    /// set: only a save from before has no such field.
    /// </summary>
    public bool GlomerulusApplied { get; set; } = true;

    /// <summary>Ids of the Stream Studio text items News manages.</summary>
    public string? NetworkBugTextId { get; set; }
    public string? LowerThirdTextId { get; set; }
    public string? TickerTextId { get; set; }

    /// <summary>
    /// The theme each managed graphic last took on. A graphic takes on the chosen theme the next time it is taken after the
    /// theme changes, so a colour she gives it in Text &amp; banners lasts until she picks another theme. Null: it was made
    /// before themes, in the classic look.
    /// </summary>
    public string? NetworkBugStyledWith { get; set; }
    public string? LowerThirdStyledWith { get; set; }
    public string? TickerStyledWith { get; set; }

    public static List<string> DefaultTickerLines() =>
    [
        "BREAKING: Kidney beans are NOT kidneys. We checked. TWICE.",
        "180 litres of news filtered today. Nonsense let through: ZERO.",
        "Bladder officials decline to comment. Very suspicious.",
        "Liver claims it filters too. The Glomerulus demands proof.",
    ];

    // A save from before The Glomerulus has no glomerulusApplied: read without one, a show is still to be brought over.
    void IJsonOnDeserializing.OnDeserializing() => GlomerulusApplied = false;

    /// <summary>
    /// Once: the old sample name becomes The Glomerulus, with its ticker if she never changed the sample one. Any other name
    /// is one she typed, even THE GLOMERULUS, so it keeps the classic look and no slogan: nothing viewers see changes until
    /// she picks a theme.
    /// </summary>
    internal void ApplyGlomerulusOnce()
    {
        if (GlomerulusApplied) return;
        GlomerulusApplied = true;
        if (string.Equals(NetworkBug, LegacyNetworkBug, StringComparison.Ordinal)
            || string.Equals(NetworkBug, "NEWS", StringComparison.Ordinal))
        {
            NetworkBug = DefaultNetworkBug;
            if (string.Equals(TickerLabel, LegacyTickerLabel, StringComparison.Ordinal) && TickerLines.SequenceEqual(LegacyTickerLines, StringComparer.Ordinal))
            {
                TickerLabel = DefaultTickerLabel;
                TickerLines = DefaultTickerLines();
            }
        }
        else
        {
            Theme = ShallotThemes.ClassicId;
            Slogan = "";
        }
    }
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
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string BroadcastName { get; set; } = "Today's broadcast";
    public ShallotMode Mode { get; set; } = ShallotMode.Record;
    public List<ShallotRundownItem> Rundown { get; set; } = [];
    public List<ShallotEdition> Editions { get; set; } = [];
    public string? ActiveEditionId { get; set; }
    public List<ShallotScript> Scripts { get; set; } = [];
    public string? SelectedScriptId { get; set; }
    public List<ShallotRundownType> RundownTypes { get; set; } = ShallotRundownTypes.Defaults();
    public string? SelectedRundownId { get; set; }
    public string? OnAirRundownId { get; set; }
    public string? RecordingRundownId { get; set; }
    public string? RecordingFilePath { get; set; }
    public string TransitionName { get; set; } = "Fade";
    public int TransitionDurationMs { get; set; } = 400;
    public ShallotGraphics Graphics { get; set; } = new();
    public ShallotPrompter Prompter { get; set; } = new();

    public ShallotRundownItem? Selected =>
        Rundown.FirstOrDefault(item => item.Id == SelectedRundownId);

    public ShallotRundownItem? OnAir =>
        Rundown.FirstOrDefault(item => item.Id == OnAirRundownId);

    [JsonIgnore]
    public ShallotEdition? ActiveEdition =>
        Editions.FirstOrDefault(edition => edition.Id == ActiveEditionId);

    [JsonIgnore]
    public ShallotScript? SelectedScript =>
        Scripts.FirstOrDefault(script => script.Id == SelectedScriptId);

    public ShallotRundownType? FindRundownType(string? id) =>
        RundownTypes.FirstOrDefault(type => type.Id == id);

    public string RundownTypeName(string? id) =>
        FindRundownType(id)?.Name ?? RundownTypes.FirstOrDefault()?.Name ?? "Report";

    public string ScriptTextFor(ShallotRundownItem item)
    {
        if (item.ScriptId is not { } scriptId)
        {
            return item.Script;
        }

        var script = Scripts.FirstOrDefault(candidate => candidate.Id == scriptId);
        if (script is null)
        {
            return item.Script;
        }

        var matching = script.Sections
            .Where(section => section.RundownTypeId == item.RundownTypeId)
            .Select(section => section.Text.Trim())
            .Where(static text => text.Length > 0)
            .ToList();
        var text = matching.Count > 0
            ? matching
            : script.Sections.Select(section => section.Text.Trim()).Where(static section => section.Length > 0);
        return string.Join(Environment.NewLine + Environment.NewLine, text);
    }

    public static ShallotState CreateDefault()
    {
        var rundown = new List<ShallotRundownItem>
        {
            new()
            {
                Kind = ShallotSegmentKind.Open,
                Slug = "Open",
                Headline = "Welcome to the TRUTH",
                Presenter = "Anchor",
                Role = "Chief Truth Officer",
                DurationSeconds = 20,
                Script = "Good evening. This is The Glomerulus, your filter to the TRUTH. Name the top story, then tell viewers what is coming up. Only the TRUTH gets through.",
            },
            new()
            {
                Kind = ShallotSegmentKind.TopStory,
                Slug = "Top story",
                Headline = "Kidney beans are NOT kidneys",
                Presenter = "Anchor",
                Role = "Lead story",
                DurationSeconds = 90,
                Script = "We checked. TWICE. Start with the newest fact. Explain why it matters, add the essential context, and end with what happens next.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Report,
                Slug = "In focus",
                Headline = "Bladder declines to comment",
                Presenter = "Reporter",
                Role = "Nephron correspondent",
                Location = "Outside Bowman's capsule",
                DurationSeconds = 75,
                Script = "Introduce the scene, explain what the pictures show, and finish with a clear fact or next step. Viewers deserve the TRUTH.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Weather,
                Slug = "Weather",
                Headline = "Outlook: stay hydrated",
                Presenter = "Weather desk",
                Role = "Hydration forecast",
                DurationSeconds = 45,
                Script = "Lead with the change viewers will notice first, then give the short-range outlook and the next useful update. Drink water. We insist.",
            },
            new()
            {
                Kind = ShallotSegmentKind.Close,
                Slug = "Close",
                Headline = "Filtered. Verified. TRUE.",
                Presenter = "Anchor",
                Role = "Chief Truth Officer",
                DurationSeconds = 20,
                Script = "Recap the most useful point, tell viewers where to find the next update, and sign off: stay filtered.",
            },
        };

        var scripts = new List<ShallotScript>();
        foreach (var item in rundown)
        {
            item.RundownTypeId = ShallotRundownTypes.IdFor(item.Kind);
            var script = new ShallotScript
            {
                Name = item.Slug,
                Sections =
                [
                    new ShallotScriptSection
                    {
                        RundownTypeId = item.RundownTypeId,
                        Text = item.Script,
                    },
                ],
            };
            item.ScriptId = script.Id;
            scripts.Add(script);
        }

        var edition = new ShallotEdition
        {
            Name = "Today's broadcast",
            Rundown = rundown,
            SelectedRundownId = null,
        };

        return new ShallotState
        {
            Rundown = rundown,
            Editions = [edition],
            ActiveEditionId = edition.Id,
            Scripts = scripts,
            SelectedScriptId = scripts.FirstOrDefault()?.Id,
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
