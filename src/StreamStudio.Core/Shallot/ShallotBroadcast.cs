using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Shallot;

/// <summary>Copies only public graphics fields into the normal overlay model. Teleprompter scripts never enter this path.</summary>
public static class ShallotBroadcast
{
    public const string NetworkBugName = "News network bug";
    public const string LowerThirdName = "News lower third";
    public const string TickerName = "News ticker";

    public static void Take(StudioState studio, ShallotState shallot, ShallotRundownItem item, DateTimeOffset now) =>
        Take(studio, shallot, item, now, includeBug: true, includeLowerThird: true, includeTicker: true, hideDisabled: true);

    /// <summary>Builds an overlay-only preview from public fields without changing either live state.</summary>
    public static StudioState Preview(StudioState studio, ShallotState shallot, ShallotRundownItem item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(shallot);
        ArgumentNullException.ThrowIfNull(item);

        var preview = StudioJson.DeepClone(studio);
        var draft = new ShallotState
        {
            Graphics = StudioJson.DeepClone(shallot.Graphics),
        };
        draft.Graphics.NetworkBugTextId ??= PreviewId(preview, "shallot-preview-network-bug");
        draft.Graphics.LowerThirdTextId ??= PreviewId(preview, "shallot-preview-lower-third");
        draft.Graphics.TickerTextId ??= PreviewId(preview, "shallot-preview-ticker");
        Take(preview, draft, item, now);
        return preview;
    }

    public static void TakeTicker(StudioState studio, ShallotState shallot, DateTimeOffset now) =>
        Take(studio, shallot, shallot.Selected ?? new ShallotRundownItem(), now, includeBug: false, includeLowerThird: false);

    public static void TakeLowerThird(StudioState studio, ShallotState shallot, ShallotRundownItem item, DateTimeOffset now) =>
        Take(studio, shallot, item, now, includeBug: false, includeTicker: false);

    public static void TakeBug(StudioState studio, ShallotState shallot, DateTimeOffset now) =>
        Take(studio, shallot, shallot.Selected ?? new ShallotRundownItem(), now, includeLowerThird: false, includeTicker: false);

    public static void Hide(StudioState studio, ShallotState shallot, bool bug = true, bool lowerThird = true, bool ticker = true)
    {
        if (bug) Hide(studio, shallot.Graphics.NetworkBugTextId);
        if (lowerThird) Hide(studio, shallot.Graphics.LowerThirdTextId);
        if (ticker) Hide(studio, shallot.Graphics.TickerTextId);
    }

    public static void TakeOffAir(StudioState studio, ShallotState shallot)
    {
        Hide(studio, shallot);
        shallot.OnAirRundownId = null;
    }

    public static bool IsVisible(StudioState studio, string? id) =>
        id is not null && studio.Texts.FirstOrDefault(text => text.Id == id)?.Visible == true;

    private static void Take(
        StudioState studio,
        ShallotState shallot,
        ShallotRundownItem item,
        DateTimeOffset now,
        bool includeBug = true,
        bool includeLowerThird = true,
        bool includeTicker = true,
        bool hideDisabled = false)
    {
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(shallot);
        ArgumentNullException.ThrowIfNull(item);
        if (includeBug && !shallot.Graphics.UseNetworkBug && hideDisabled)
        {
            Hide(studio, shallot.Graphics.NetworkBugTextId);
        }
        else if (includeBug && shallot.Graphics.UseNetworkBug)
        {
            var bug = GetOrAdd(studio, shallot.Graphics.NetworkBugTextId, TextKind.Banner, NetworkBugName, NetworkBugBox);
            shallot.Graphics.NetworkBugTextId = bug.Id;
            bug.Text = shallot.Graphics.NetworkBug;
            Show(bug, now);
        }

        if (includeLowerThird && !shallot.Graphics.UseLowerThird && hideDisabled)
        {
            Hide(studio, shallot.Graphics.LowerThirdTextId);
        }
        else if (includeLowerThird && shallot.Graphics.UseLowerThird)
        {
            var lower = GetOrAdd(studio, shallot.Graphics.LowerThirdTextId, TextKind.LowerThird, LowerThirdName, LowerThirdBox);
            shallot.Graphics.LowerThirdTextId = lower.Id;
            lower.Text = item.Presenter;
            lower.Subtitle = string.IsNullOrWhiteSpace(item.Location) ? item.Role : $"{item.Role}  •  {item.Location}";
            Show(lower, now);
        }

        if (includeTicker && !shallot.Graphics.UseTicker && hideDisabled)
        {
            Hide(studio, shallot.Graphics.TickerTextId);
        }
        else if (includeTicker && shallot.Graphics.UseTicker)
        {
            var ticker = GetOrAdd(studio, shallot.Graphics.TickerTextId, TextKind.Ticker, TickerName, TickerBox);
            shallot.Graphics.TickerTextId = ticker.Id;
            var headlines = shallot.Graphics.TickerLines.Where(static line => !string.IsNullOrWhiteSpace(line)).ToArray();
            ticker.Text = headlines.Length == 0
                ? shallot.Graphics.TickerLabel
                : $"{shallot.Graphics.TickerLabel}  •  {string.Join("  •  ", headlines)}";
            ticker.TickerSpeed = shallot.Graphics.TickerSpeed;
            Show(ticker, now);
        }
    }

    private static TextItem GetOrAdd(
        StudioState studio,
        string? id,
        TextKind kind,
        string name,
        Func<int, LayoutBox> makeBox)
    {
        var existing = studio.Texts.FirstOrDefault(text => text.Id == id);
        if (existing is not null)
        {
            existing.Kind = kind;
            existing.Name = name;
            existing.Scenes = null;
            return existing;
        }

        var item = new TextItem
        {
            Id = id ?? StudioIds.New(),
            Name = name,
            Kind = kind,
            Scenes = null,
            Box = makeBox(NextZ(studio)),
            Style = kind switch
            {
                TextKind.Banner => new TextStyle
                {
                    FontFamily = "Bahnschrift SemiCondensed",
                    FontSize = 32,
                    Bold = true,
                    Color = "#FFFFFF",
                    Background = "rgba(184,32,48,0.98)",
                    Align = "center",
                },
                TextKind.LowerThird => new TextStyle
                {
                    FontFamily = "Bahnschrift SemiCondensed",
                    FontSize = 42,
                    Bold = true,
                    Color = "#FFFFFF",
                    Background = "rgba(10,16,24,0.96)",
                    Align = "left",
                },
                _ => new TextStyle
                {
                    FontFamily = "Bahnschrift SemiCondensed",
                    FontSize = 30,
                    Bold = true,
                    Color = "#FFFFFF",
                    Background = "rgba(5,8,13,0.98)",
                    Align = "left",
                },
            },
            Animation = kind == TextKind.Ticker ? ShowAnimation.Fade : ShowAnimation.Slide,
        };
        studio.Texts.Add(item);
        return item;
    }

    private static void Show(TextItem item, DateTimeOffset now)
    {
        item.Visible = true;
        item.ShownAt = now;
        item.AutoHideSeconds = null;
        item.SceneIntroSeconds = null;
    }

    private static void Hide(StudioState studio, string? id)
    {
        if (id is not null && studio.Texts.FirstOrDefault(text => text.Id == id) is { } item)
        {
            item.Visible = false;
        }
    }

    private static int NextZ(StudioState studio)
    {
        var boxes = studio.OccupiedBoxes().Select(box => box.Z).ToArray();
        return boxes.Length == 0 ? 1000 : boxes.Max() + 1;
    }

    private static string PreviewId(StudioState studio, string preferred)
    {
        var id = preferred;
        while (studio.Texts.Any(text => text.Id == id)) id += "-";
        return id;
    }

    private static LayoutBox NetworkBugBox(int z) => new() { X = 1620, Y = 48, Width = 248, Height = 72, Z = z };
    private static LayoutBox LowerThirdBox(int z) => new() { X = 76, Y = 800, Width = 940, Height = 140, Z = z };
    private static LayoutBox TickerBox(int z) => new() { X = 0, Y = 1000, Width = 1920, Height = 80, Z = z };
}
