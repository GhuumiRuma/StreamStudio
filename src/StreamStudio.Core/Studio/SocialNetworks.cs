namespace StreamStudio.Core.Studio;

/// <summary>One kind of social media account the viewer can add: how to name it and how it looks on stream.</summary>
/// <param name="Id">Saved in studio.json, so it never changes.</param>
/// <param name="Prefix">Put before a plain name when it's shown ("@" for most networks).</param>
/// <param name="KeepAddress">Show the whole address, not just the name (an invite link or a website).</param>
/// <param name="Color">The network's own colour, used to tint its icon or name badge.</param>
/// <param name="Logo">A file next to the overlay page's other pictures, or null to show the network's name in a badge instead.</param>
public sealed record SocialNetwork(string Id, string Name, string Prefix, bool KeepAddress, string Color, string? Logo, string Example);

public static class SocialNetworks
{
    // A logo is only shipped where the repository's brand-rules notes (THIRD-PARTY-NOTICES.md) allow it; every other network shows its name in a badge.
    public static IReadOnlyList<SocialNetwork> All { get; } =
    [
        new("twitch", "Twitch", "", false, "#9146FF", "platform-twitch.svg", "yourname"),
        new("youtube", "YouTube", "@", false, "#FF0000", null, "yourname"),
        new("tiktok", "TikTok", "@", false, "#FE2C55", null, "yourname"),
        new("instagram", "Instagram", "@", false, "#E4405F", null, "yourname"),
        new("x", "X", "@", false, "#FFFFFF", null, "yourname"),
        new("facebook", "Facebook", "", false, "#1877F2", null, "yourpage"),
        new("discord", "Discord", "", true, "#5865F2", null, "discord.gg/yourserver"),
        new("kick", "Kick", "", false, "#53FC18", null, "yourname"),
        new("threads", "Threads", "@", false, "#FFFFFF", null, "yourname"),
        new("bluesky", "Bluesky", "@", false, "#1185FE", null, "yourname.bsky.social"),
        new("reddit", "Reddit", "u/", false, "#FF4500", null, "yourname"),
        new("patreon", "Patreon", "", false, "#FF424D", null, "yourname"),
        new("kofi", "Ko-fi", "", false, "#FF5E5B", null, "yourname"),
        new("website", "Website", "", true, "#A78BFA", null, "yoursite.com"),
    ];

    /// <summary>The logo files the overlay page may serve for social media bars.</summary>
    public static IReadOnlyList<string> LogoFiles { get; } = All.Select(n => n.Logo).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    public static SocialNetwork? Find(string? id) => All.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    public static SocialNetwork Twitch { get; } = All.First(n => n.Id == "twitch");

    /// <summary>The network for an id, or the plain "Website" look when the id isn't known.</summary>
    public static SocialNetwork Get(string? id) => Find(id) ?? All.First(n => n.Id == "website");
}

/// <summary>What a social media account looks like in the overlay page: ready to draw, with no catalogue needed there.</summary>
public sealed record SocialAccountView(string Id, string Network, string Name, string Color, string? Icon, string Label);

/// <summary>An account she removed, kept for Undo: the account, where it was in her list and the bars that had picked it.</summary>
public sealed record RemovedSocialAccount(SocialLink Account, int Index, IReadOnlyList<string> BarIds);

public static class SocialLinks
{
    private const int MaxLabelLength = 60;

    /// <summary>The text shown for an account: a name such as "@myname", whether the viewer typed a name or pasted an address.</summary>
    public static string Display(string? networkId, string? handle)
    {
        var text = (handle ?? "").Trim();
        if (text.Length == 0)
        {
            return "";
        }

        var network = SocialNetworks.Get(networkId);
        string result;
        if (LooksLikeAddress(text))
        {
            var address = StripAddress(text);
            result = network.KeepAddress ? address : WithPrefix(network, LastPart(address));
        }
        else
        {
            result = network.KeepAddress || text.Contains('/') ? text.TrimStart('@') : WithPrefix(network, text);
        }

        return result.Length <= MaxLabelLength ? result : result[..MaxLabelLength];
    }

    public static string Display(SocialLink link) => Display(link.Network, link.Handle);

    /// <summary>Whether a social media bar is set to show this account. A bar with no list shows every account that is switched on.</summary>
    public static bool IsPicked(TextItem bar, string accountId) =>
        bar.SocialIds is null || bar.SocialIds.Contains(accountId, StringComparer.Ordinal);

    /// <summary>Picks an account for one bar, or leaves it out. Once every account is picked again the bar goes back to "every account", so accounts added later show too.</summary>
    public static void SetPicked(TextItem bar, string accountId, bool picked, IEnumerable<string> allAccountIds) =>
        bar.SocialIds = ListSelection.Set(bar.SocialIds, accountId, picked, allAccountIds);

    /// <summary>
    /// Whether a bar's card offers its accounts to pick: once she has more than one, or while the bar keeps its own list,
    /// so a bar left empty by a removed account can pick the one that's left.
    /// </summary>
    public static bool CanPickAccounts(TextItem bar, int accountCount) =>
        accountCount > 1 || (accountCount == 1 && bar.SocialIds is not null);

    /// <summary>
    /// What Undo needs before she removes an account: the account, its place in her list and the bars that picked it
    /// (removing it takes it out of their lists). Null when there's no such account.
    /// </summary>
    public static RemovedSocialAccount? Remember(StudioState state, string accountId)
    {
        var index = state.Socials.FindIndex(l => string.Equals(l.Id, accountId, StringComparison.Ordinal));
        if (index < 0)
        {
            return null;
        }

        var barIds = state.Texts
            .Where(t => t.SocialIds?.Contains(accountId, StringComparer.Ordinal) == true)
            .Select(t => t.Id)
            .ToList();
        return new RemovedSocialAccount(StudioJson.DeepClone(state.Socials[index]), index, barIds);
    }

    /// <summary>Undoes removing an account: puts it back where it was and back in the bars that had picked it. A bar that shows every account by now shows it anyway.</summary>
    public static void Restore(StudioState state, RemovedSocialAccount removed)
    {
        var id = removed.Account.Id;
        state.Socials.Insert(Math.Min(removed.Index, state.Socials.Count), StudioJson.DeepClone(removed.Account));
        foreach (var bar in state.Texts)
        {
            if (bar.SocialIds is { } picked && removed.BarIds.Contains(bar.Id, StringComparer.Ordinal) && !picked.Contains(id, StringComparer.Ordinal))
            {
                picked.Add(id);
            }
        }
    }

    /// <summary>The accounts that are switched on and have something to show, ready for the overlay page, in the viewer's order.</summary>
    public static IReadOnlyList<SocialAccountView> ForOverlay(IEnumerable<SocialLink> links)
    {
        var views = new List<SocialAccountView>();
        foreach (var link in links)
        {
            if (!link.Enabled)
            {
                continue;
            }

            var label = Display(link);
            if (label.Length == 0)
            {
                continue;
            }

            var network = SocialNetworks.Get(link.Network);
            views.Add(new SocialAccountView(link.Id, network.Id, network.Name, network.Color, network.Logo, label));
        }

        return views;
    }

    private static bool LooksLikeAddress(string text) =>
        text.Contains("://", StringComparison.Ordinal)
        || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
        || (text.IndexOf('/') is var slash and > 0 && text.IndexOf('.') is var dot and >= 0 && dot < slash);

    private static string StripAddress(string text)
    {
        var address = text;
        var scheme = address.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            address = address[(scheme + 3)..];
        }

        var cut = address.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            address = address[..cut];
        }

        address = address.TrimEnd('/');
        return address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address[4..] : address;
    }

    private static string LastPart(string address)
    {
        var slash = address.LastIndexOf('/');
        return slash >= 0 ? address[(slash + 1)..] : address;
    }

    private static string WithPrefix(SocialNetwork network, string name)
    {
        var bare = name.TrimStart('@');
        return bare.Length == 0 ? "" : network.Prefix + bare;
    }
}
