using System.Globalization;
using System.Net;
using System.Net.Sockets;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

/// <summary>What Stream Studio found when it looked up her other PC on the home network.</summary>
/// <param name="Addresses">Her other PC's addresses, sorted, without this PC's own (loopback) addresses.</param>
/// <param name="NotFound">The names Stream Studio couldn't find.</param>
public sealed record LanLookup(IReadOnlyList<IPAddress> Addresses, IReadOnlyList<string> NotFound)
{
    public static LanLookup None { get; } = new([], []);

    public bool SameAddresses(LanLookup other) => Addresses.SequenceEqual(other.Addresses);
}

/// <summary>"Allow OBS on another PC", as the relay runs it right now.</summary>
/// <param name="Listening">The relay listens on the home network, so her other PC can reach it.</param>
/// <param name="ServerUrl">What OBS on her other PC uses as Server, e.g. rtmp://192.168.1.10:1935. Null when this PC's address on the home network isn't known.</param>
/// <param name="OtherPcFound">Stream Studio found her other PC, so that PC can send.</param>
/// <param name="Message">Plain words about who can send.</param>
public sealed record LanIngestStatus(bool Listening, string? ServerUrl, bool OtherPcFound, string? Message)
{
    public static LanIngestStatus Off { get; } = new(false, null, false, null);
}

/// <summary>
/// "Allow OBS on another PC": which computers may send her picture to Stream Studio. Only this PC and her other PC are
/// let in (the PC Stream Studio controls OBS on, and the one she names in Settings), and nobody can push off a picture
/// that's already arriving. The picture and the key still cross her home network without a secure connection, and so
/// do the browser sources' addresses (Streamlabs widget links, with their tokens) when Stream Studio controls OBS there.
/// </summary>
public static class LanIngest
{
    /// <summary>The longest computer name Stream Studio accepts (the longest a network name can be).</summary>
    public const int MaxNameLength = 253;

    public const string NoOtherPcMessage = "Add your other PC's name or address. Until then, only this PC can send to Stream Studio.";

    public const string FoundMessage = "Only your other PC and this PC can send to Stream Studio.";

    public const string LookingMessage = "Looking for your other PC on your network…";

    public const string NoAddressMessage = "Stream Studio can't find this PC's address on your home network. Check that this PC is connected.";

    public const string SecurityNote = "Your picture, and the stream key OBS uses for Stream Studio, cross your home network without a secure connection. So do the web addresses in your browser sources, like Streamlabs widget links, when Stream Studio controls OBS on that PC. Use this only on a home network you trust.";

    /// <summary>This PC only. Every helper that reads or controls the relay uses these too.</summary>
    internal static readonly IReadOnlyList<string> LoopbackRanges = ["127.0.0.1/32", "::1/128"];

    /// <summary>A made-up address (reserved for examples) used only to ask Windows which network leads outside; nothing is sent to it.</summary>
    private static readonly IPAddress RouteProbe = IPAddress.Parse("192.0.2.1");

    /// <summary>True when the relay should listen on the home network: she allowed it, and her own OBS sends (the built-in engine runs on this PC).</summary>
    public static bool IsWanted(AppSettings settings) => settings.Relay.AllowLanIngest && !settings.UsesBuiltInEngine();

    /// <summary>
    /// Why her other PC isn't let in. An IPv6 address (one with ':') can't be: the relay only listens for addresses like
    /// 192.168.1.20.
    /// </summary>
    public static string NotFoundMessage(string name) => name.Contains(':', StringComparison.Ordinal)
        ? $"Stream Studio can't use “{name}” for your other PC. Type its address that looks like 192.168.1.20 instead, or its name."
        : $"Stream Studio can't find “{name}” on your network. Check the name, or type its address instead.";

    /// <summary>True when Stream Studio controls her own OBS on another computer (that computer is let in by itself).</summary>
    public static bool ObsIsOnAnotherPc(AppSettings settings) => !settings.UsesBuiltInEngine() && !ObsProcessManager.IsLocalHost(settings.Obs.Host);

    /// <summary>A name she typed, trimmed; null when it's blank or too long.</summary>
    public static string? NormalizeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > MaxNameLength ? null : trimmed;
    }

    /// <summary>True for an address (like 192.168.1.20) or a computer name (letters, digits, '-', '_' and dots).</summary>
    public static bool IsValidName(string? value) => NormalizeName(value) is { } name && (ParseAddress(name) is not null || IsHostName(name));

    /// <summary>Her other PC's names: the computer Stream Studio controls OBS on (when it isn't this one) and the one she typed.</summary>
    public static IReadOnlyList<string> OtherPcNames(AppSettings settings)
    {
        var names = new List<string>(2);
        if (ObsIsOnAnotherPc(settings))
        {
            names.Add(settings.Obs.Host.Trim());
        }

        if (NormalizeName(settings.Relay.LanPublisherAddress) is { } typed && !names.Contains(typed, StringComparer.OrdinalIgnoreCase))
        {
            names.Add(typed);
        }

        return names;
    }

    /// <summary>True when every name is an address, so looking them up needs no network.</summary>
    public static bool AllAddresses(IReadOnlyList<string> names) => names.All(n => ParseAddress(n) is not null);

    /// <summary>
    /// Who may send the normal picture when the relay listens on the home network: this PC, plus her other PC's
    /// four-number addresses (the only kind the relay listens for).
    /// </summary>
    public static IReadOnlyList<string> AllowedRanges(IEnumerable<IPAddress> otherPc) =>
        [.. LoopbackRanges, .. otherPc.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => $"{a}/32")];

    /// <summary>
    /// Finds her other PC's addresses. Addresses she typed need no lookup; names are looked up with <paramref name="resolve"/>
    /// (Windows' own name lookup in the app), each within <paramref name="timeout"/>. Nothing is sent to her other PC.
    /// </summary>
    public static async Task<LanLookup> LookUpAsync(IReadOnlyList<string> names, Func<string, CancellationToken, Task<IPAddress[]>> resolve, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(resolve);
        var found = new List<IPAddress>();
        var notFound = new List<string>();
        foreach (var name in names)
        {
            IPAddress[] addresses = [];
            if (ParseAddress(name) is { } literal)
            {
                addresses = [literal];
            }
            else if (IsHostName(name))
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeout);
                try
                {
                    addresses = await resolve(name.TrimEnd('.'), cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                catch (SocketException) { }
                catch (ArgumentException) { }
            }

            var usable = addresses.Select(Usable).OfType<IPAddress>().ToArray();
            if (usable.Length == 0)
            {
                notFound.Add(name);
            }
            else
            {
                found.AddRange(usable);
            }
        }

        var sorted = found.Distinct().OrderBy(a => a.AddressFamily).ThenBy(a => Convert.ToHexString(a.GetAddressBytes()), StringComparer.Ordinal).ToArray();
        return new LanLookup(sorted, notFound);
    }

    /// <summary>
    /// This PC's address on the network that leads to <paramref name="remote"/> (or outside, without one). Windows only
    /// picks the route: a UDP "connect" sends nothing.
    /// </summary>
    public static IPAddress? LocalAddressToward(IPAddress? remote)
    {
        var target = remote is { AddressFamily: AddressFamily.InterNetwork } ? remote : RouteProbe;
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(target, 9);
            return socket.LocalEndPoint is IPEndPoint { Address: var local } && !IPAddress.IsLoopback(local) && !local.Equals(IPAddress.Any) ? local : null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>The Server OBS on her other PC uses.</summary>
    public static string ServerUrl(IPAddress local, int port) =>
        local.AddressFamily == AddressFamily.InterNetworkV6 ? $"rtmp://[{local}]:{port}" : $"rtmp://{local}:{port}";

    /// <summary>
    /// The status Settings shows: who can send, and what OBS on her other PC uses as Server.
    /// </summary>
    /// <param name="lookedUp">False until the first lookup of her other PC's names has finished.</param>
    public static LanIngestStatus Describe(IReadOnlyList<string> names, LanLookup lookup, bool lookedUp, int port, Func<IPAddress?, IPAddress?> localAddressToward)
    {
        var towardOtherPc = lookup.Addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        var local = localAddressToward(towardOtherPc) ?? (towardOtherPc is null ? null : localAddressToward(null));
        var serverUrl = local is null ? null : ServerUrl(local, port);
        var found = lookup.Addresses.Count > 0;
        string message;
        if (names.Count == 0)
        {
            message = NoOtherPcMessage;
        }
        else if (!lookedUp && !found)
        {
            message = LookingMessage;
        }
        else if (lookup.NotFound.Count > 0)
        {
            message = NotFoundMessage(lookup.NotFound[0]);
        }
        else
        {
            message = FoundMessage;
        }

        if (serverUrl is null)
        {
            message = NoAddressMessage;
        }

        return new LanIngestStatus(true, serverUrl, found, message);
    }

    /// <summary>
    /// An address she typed: four numbers (like 192.168.1.20), also when written the IPv6 way (::ffff:192.168.1.20).
    /// Other IPv6 addresses give null: the relay listens on 0.0.0.0, which takes four-number addresses only, so her other
    /// PC can't send from one. Anything without ':' that isn't four numbers is a name.
    /// </summary>
    internal static IPAddress? ParseAddress(string name)
    {
        var text = name.Length > 2 && name[0] == '[' && name[^1] == ']' ? name[1..^1] : name;
        if (text.Contains(':', StringComparison.Ordinal))
        {
            return IPAddress.TryParse(text, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6 ? Usable(v6) : null;
        }

        var parts = text.Split('.');
        if (parts.Length != 4 || !parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        var bytes = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return null;
            }
        }

        return Usable(new IPAddress(bytes));
    }

    /// <summary>A computer name: dot-separated parts of letters, digits, '-' and '_' (not just numbers, which would be a mistyped address).</summary>
    internal static bool IsHostName(string name)
    {
        var labels = name.EndsWith('.') ? name[..^1].Split('.') : name.Split('.');
        return name.Length <= MaxNameLength
            && labels.All(l => l.Length is > 0 and <= 63 && l.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            && !labels.All(l => l.All(char.IsAsciiDigit));
    }

    /// <summary>
    /// A four-number address another PC can send from: never this PC's own, "any", broadcast or multicast. IPv6
    /// addresses give null (the relay doesn't listen for them), except four-number ones written the IPv6 way.
    /// </summary>
    private static IPAddress? Usable(IPAddress address)
    {
        var value = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (value.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(value) || value.Equals(IPAddress.Any) || value.Equals(IPAddress.Broadcast))
        {
            return null;
        }

        var first = value.GetAddressBytes()[0];
        return first is >= 224 and <= 239 ? null : value;
    }
}
