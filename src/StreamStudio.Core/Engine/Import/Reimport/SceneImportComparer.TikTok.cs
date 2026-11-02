using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using ChangeKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChangeKind;
using ChoiceKind = StreamStudio.Core.Engine.Import.Reimport.SceneImportChoiceKind;

namespace StreamStudio.Core.Engine.Import.Reimport;

// What TikTok viewers see in a scene is kept in each item's private settings, apart from the Twitch layout, so it's
// compared, brought over and remembered on its own. Things are matched by what they show and which copy of it they
// are, so a TikTok layout can land on her own copy of a scene without touching anything else in it.
internal static partial class SceneImportComparer
{
    private const string TikTokPrefix = "tiktok:";
    private const string TwitchLayoutStays = " Your Twitch layout stays as it is.";

    // The ledger's hash for a scene where everything follows the Twitch picture on TikTok.
    private const string NoTikTokLayout = "none";

    private readonly record struct ItemKey(string Source, int Nth);

    private static string TikTokHash(JsonObject scene)
    {
        var arranged = new List<(ItemKey Key, JsonObject Arrangement)>();
        foreach (var (key, item) in KeyedItems(scene))
        {
            if (TikTokArrangement(item) is { } arrangement)
            {
                arranged.Add((key, arrangement));
            }
        }

        if (arranged.Count == 0)
        {
            return NoTikTokLayout;
        }

        var list = new JsonArray();
        foreach (var (key, arrangement) in arranged.OrderBy(a => a.Key.Source, StringComparer.Ordinal).ThenBy(a => a.Key.Nth))
        {
            list.Add(new JsonObject { ["source"] = key.Source, ["nth"] = key.Nth, ["tiktok"] = CanonicalArrangement(arrangement) });
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(list.ToJsonString())));
    }

    // Offers her vertical (phone) layout as the scene's TikTok layout. Never offers to take away a TikTok layout she has.
    private static SceneImportChange? TikTokChange(Entry theirs, Entry mine, ImportLedgerItem? last, string app)
    {
        var theirHash = TikTokHash(theirs.Source);
        if (theirHash == NoTikTokLayout)
        {
            return null;
        }

        var myHash = TikTokHash(mine.Source);
        var verdict = ThreeWay(myHash, theirHash, last);
        if (verdict is Verdict.Same or Verdict.NotChangedThere)
        {
            return null;
        }

        var name = theirs.Name;
        var id = TikTokPrefix + name;
        var preview = TikTokPreview(theirs.Source);
        if (verdict == Verdict.Different && myHash == NoTikTokLayout)
        {
            return new SceneImportChange(
                id, ChangeKind.TikTokLayout, name, $"TikTok layout for “{name}”",
                $"Your vertical (phone) layout in {app} can decide what TikTok viewers see in this scene." + TwitchLayoutStays,
                preview, false, ChoiceKind.UseTheirs,
                [Choice(ChoiceKind.UseTheirs, "Bring it over"), Choice(ChoiceKind.KeepMine, "Skip")]);
        }

        if (verdict == Verdict.SafeUpdate)
        {
            return new SceneImportChange(
                id, ChangeKind.TikTokLayout, name, $"TikTok layout for “{name}” changed in {app}",
                "You haven't changed what TikTok viewers see in this scene since it came over, so it's safe to update." + TwitchLayoutStays,
                preview, false, ChoiceKind.UseTheirs,
                [Choice(ChoiceKind.UseTheirs, "Update it"), Choice(ChoiceKind.KeepMine, "Keep mine")]);
        }

        var (title, summary) = verdict switch
        {
            Verdict.ChangedInBoth => ($"TikTok layout for “{name}” changed in both apps",
                $"You changed what TikTok viewers see in this scene, and your vertical (phone) layout changed in {app} too."),
            Verdict.ChangedAgain => ($"TikTok layout for “{name}” changed in {app} again",
                $"You kept your own TikTok layout last time, and your vertical (phone) layout has changed in {app} since."),
            _ => ($"TikTok layout for “{name}” is different in {app}",
                "You've arranged what TikTok viewers see in this scene yourself."),
        };
        return new SceneImportChange(
            id, ChangeKind.TikTokLayout, name, title, summary + " Stream Studio keeps yours unless you pick something else.",
            preview, true, ChoiceKind.KeepMine,
            [Choice(ChoiceKind.KeepMine, "Keep mine"), Choice(ChoiceKind.UseTheirs, $"Use the {app} version")]);
    }

    private static string TikTokPreview(JsonObject scene)
    {
        var placed = 0;
        var hidden = 0;
        foreach (var (_, item) in KeyedItems(scene))
        {
            if (TikTokArrangement(item) is not { } arrangement)
            {
                continue;
            }

            if (!IsHiddenOnTikTok(arrangement))
            {
                placed++;
            }
            else if (GetBool(item["visible"], false))
            {
                hidden++;
            }
        }

        var where = $"Places {Things(placed)} where your vertical (phone) layout has {(placed == 1 ? "it" : "them")}";
        return (placed, hidden) switch
        {
            ( > 0, > 0) => $"{where}, and hides {hidden.ToString(CultureInfo.InvariantCulture)} on TikTok.",
            ( > 0, _) => where + ".",
            (_, > 0) => $"Hides {Things(hidden)} on TikTok.",
            _ => "Nothing TikTok viewers see right now changes.",
        };
    }

    private static string Things(int count) =>
        count == 1 ? "1 thing" : count.ToString(CultureInfo.InvariantCulture) + " things";

    // The incoming TikTok layout on the things her scene shares with it. Things only she has keep their own.
    private static void UseTheirTikTokLayout(JsonObject mine, JsonObject theirs)
    {
        var incoming = KeyedItems(theirs).ToDictionary(k => k.Key, k => k.Item);
        foreach (var (key, item) in KeyedItems(mine))
        {
            if (incoming.TryGetValue(key, out var source))
            {
                SetTikTokArrangement(item, TikTokArrangement(source));
            }
        }
    }

    // The scene came over from the other app, but what TikTok viewers see stays the way she had it.
    private static void KeepMyTikTokLayout(JsonObject replacement, JsonObject old)
    {
        var hers = KeyedItems(old).ToDictionary(k => k.Key, k => k.Item);
        foreach (var (key, item) in KeyedItems(replacement))
        {
            SetTikTokArrangement(item, hers.TryGetValue(key, out var mine) ? TikTokArrangement(mine) : null);
        }
    }

    private static void SetTikTokArrangement(JsonObject item, JsonObject? arrangement)
    {
        if (arrangement is null)
        {
            (item["private_settings"] as JsonObject)?.Remove(EngineProtocol.TikTokArrangementKey);
            return;
        }

        if (item["private_settings"] is not JsonObject settings)
        {
            settings = new JsonObject();
            item["private_settings"] = settings;
        }

        settings[EngineProtocol.TikTokArrangementKey] = arrangement.DeepClone();
    }

    // Each item with what it shows and which copy of that it is, bottom to top.
    private static List<(ItemKey Key, JsonObject Item)> KeyedItems(JsonObject container)
    {
        var result = new List<(ItemKey Key, JsonObject Item)>();
        if ((container["settings"] as JsonObject)?["items"] is not JsonArray items)
        {
            return result;
        }

        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items.OfType<JsonObject>())
        {
            if (GetBool(item["group_item_backup"], false) || ItemRef(item) is not { } name)
            {
                continue;
            }

            var nth = copies.GetValueOrDefault(name);
            copies[name] = nth + 1;
            result.Add((new ItemKey(name, nth), item));
        }

        return result;
    }

    // Null when the item just follows the Twitch picture on TikTok, which is how the engine reads it too. An item she
    // chose to show there anyway (a chat box from another site, which TikTok hides by default) keeps that choice.
    private static JsonObject? TikTokArrangement(JsonObject item)
    {
        if ((item["private_settings"] as JsonObject)?[EngineProtocol.TikTokArrangementKey] is not JsonObject arrangement)
        {
            return null;
        }

        return arrangement["transform"] is JsonObject || IsHiddenOnTikTok(arrangement) || IsShownOnTikTok(arrangement) ? arrangement : null;
    }

    private static bool IsHiddenOnTikTok(JsonObject arrangement) =>
        arrangement["shown"] is JsonValue shown && shown.GetValueKind() == JsonValueKind.False;

    private static bool IsShownOnTikTok(JsonObject arrangement) =>
        arrangement["shown"] is JsonValue shown && shown.GetValueKind() == JsonValueKind.True;

    // Only what the engine reads, with numbers to a thousandth: the engine saves them from floats.
    private static JsonObject CanonicalArrangement(JsonObject arrangement)
    {
        var result = new JsonObject();
        if (arrangement["transform"] is JsonObject transform)
        {
            result["transform"] = ToThousandths(transform);
        }

        if (IsHiddenOnTikTok(arrangement))
        {
            result["shown"] = false;
        }
        else if (IsShownOnTikTok(arrangement))
        {
            result["shown"] = true;
        }

        return result;
    }

    private static JsonNode? ToThousandths(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (value is not null)
                    {
                        result[key] = ToThousandths(value);
                    }
                }

                return result;
            case JsonValue value when ReadNumber(value) is { } number:
                var scaled = number * 1000;
                return JsonValue.Create(double.IsFinite(scaled) ? (long)Math.Round(Math.Clamp(scaled, -9e15, 9e15), MidpointRounding.AwayFromZero) : 0);
            default:
                return Canonical(node);
        }
    }
}
