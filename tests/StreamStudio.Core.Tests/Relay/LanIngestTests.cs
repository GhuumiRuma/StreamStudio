using System.Net;
using System.Net.Sockets;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>"Allow OBS on another PC": which computers may send, found without touching a real network.</summary>
public sealed class LanIngestTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20")]
    [InlineData("10.0.0.5", "10.0.0.5")]
    [InlineData("::ffff:192.168.1.20", "192.168.1.20")]
    [InlineData("[::ffff:192.168.1.20]", "192.168.1.20")]
    public void ParseAddress_ReadsAddressesAnotherPcCanSendFrom(string text, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), LanIngest.ParseAddress(text));

    // The relay listens on 0.0.0.0, which takes addresses like 192.168.1.20 only.
    [Theory]
    [InlineData("fe80::1")]
    [InlineData("[fe80::1]")]
    [InlineData("fe80::1%12")]
    [InlineData("2001:db8::7")]
    public void ParseAddress_RefusesIPv6Addresses(string text) => Assert.Null(LanIngest.ParseAddress(text));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.5.5.5")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void ParseAddress_RefusesThisPcAndAddressesNobodySendsFrom(string text) => Assert.Null(LanIngest.ParseAddress(text));

    [Theory]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.256")]
    [InlineData("1.2.3.4.5")]
    [InlineData("0x7f.0.0.1")]
    [InlineData("1.2.3.-4")]
    [InlineData("1..2.3")]
    [InlineData("1234.1.1.1")]
    [InlineData("studio-pc")]
    [InlineData("not:an:address")]
    public void ParseAddress_TreatsOtherTextAsNotAnAddress(string text) => Assert.Null(LanIngest.ParseAddress(text));

    [Theory]
    [InlineData("studio-pc", true)]
    [InlineData("STUDIO_PC.local", true)]
    [InlineData("studio-pc.", true)]
    [InlineData("pc2", true)]
    [InlineData("my pc", false)]
    [InlineData("pc!", false)]
    [InlineData("a..b", false)]
    [InlineData(".studio", false)]
    [InlineData("192.168.1", false)]
    [InlineData("12345", false)]
    [InlineData("büro-pc", false)]
    public void IsHostName_AcceptsComputerNamesOnly(string text, bool expected) => Assert.Equal(expected, LanIngest.IsHostName(text));

    [Fact]
    public void IsHostName_RefusesOverlongNames()
    {
        Assert.True(LanIngest.IsHostName(new string('a', 63)));
        Assert.False(LanIngest.IsHostName(new string('a', 64)));
        Assert.False(LanIngest.IsHostName(string.Join('.', Enumerable.Repeat(new string('a', 63), 4))));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  studio-pc  ", "studio-pc")]
    [InlineData("192.168.1.20", "192.168.1.20")]
    public void NormalizeName_TrimsAndDropsBlanks(string? typed, string? expected) => Assert.Equal(expected, LanIngest.NormalizeName(typed));

    [Fact]
    public void NormalizeName_DropsNamesLongerThanANetworkNameCanBe()
    {
        Assert.Equal(LanIngest.MaxNameLength, LanIngest.NormalizeName(new string('a', LanIngest.MaxNameLength))!.Length);
        Assert.Null(LanIngest.NormalizeName(new string('a', LanIngest.MaxNameLength + 1)));
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData(" studio-pc ", true)]
    [InlineData("[fe80::1]", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("my pc", false)]
    [InlineData("rtmp://192.168.1.20", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidName_AcceptsAnAddressOrAComputerName(string? typed, bool expected) => Assert.Equal(expected, LanIngest.IsValidName(typed));

    [Theory]
    [InlineData("127.0.0.1", null, false)]
    [InlineData("localhost", null, false)]
    [InlineData("", null, false)]
    [InlineData("192.168.1.30", null, true)]
    [InlineData("studio-pc", null, true)]
    [InlineData("127.obs.example.com", null, true)]
    [InlineData("192.168.1.30", VideoEngineKind.OwnObs, true)]
    [InlineData("192.168.1.30", VideoEngineKind.BuiltIn, false)]
    public void ObsIsOnAnotherPc_OnlyWhenHerOwnObsRunsElsewhere(string host, VideoEngineKind? engine, bool expected)
    {
        var settings = new AppSettings { VideoEngine = engine };
        settings.Obs.Host = host;

        Assert.Equal(expected, LanIngest.ObsIsOnAnotherPc(settings));
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(true, VideoEngineKind.OwnObs, true)]
    [InlineData(true, VideoEngineKind.BuiltIn, false)]
    public void IsWanted_OnlyWhenAllowedAndHerOwnObsSends(bool allowed, VideoEngineKind? engine, bool expected)
    {
        var settings = new AppSettings { VideoEngine = engine };
        settings.Relay.AllowLanIngest = allowed;

        Assert.Equal(expected, LanIngest.IsWanted(settings));
    }

    [Fact]
    public void OtherPcNames_ListsTheObsComputerFirstThenTheTypedName()
    {
        var settings = new AppSettings();
        settings.Obs.Host = " 192.168.1.30 ";
        settings.Relay.LanPublisherAddress = " studio-pc ";

        Assert.Equal(["192.168.1.30", "studio-pc"], LanIngest.OtherPcNames(settings));
    }

    [Fact]
    public void OtherPcNames_ListsTheSameComputerOnce()
    {
        var settings = new AppSettings();
        settings.Obs.Host = "Studio-PC";
        settings.Relay.LanPublisherAddress = "studio-pc";

        Assert.Equal(["Studio-PC"], LanIngest.OtherPcNames(settings));
    }

    [Theory]
    [InlineData("127.0.0.1", null, null)]
    [InlineData("127.0.0.1", "  ", null)]
    [InlineData("127.0.0.1", "192.168.1.31", "192.168.1.31")]
    public void OtherPcNames_WithObsOnThisPc_UsesOnlyTheTypedName(string host, string? typed, string? expected)
    {
        var settings = new AppSettings();
        settings.Obs.Host = host;
        settings.Relay.LanPublisherAddress = typed;
        string[] want = expected is null ? [] : [expected];

        Assert.Equal(want, LanIngest.OtherPcNames(settings));
    }

    [Fact]
    public void OtherPcNames_WithTheBuiltInEngine_IgnoresTheObsComputer()
    {
        var settings = new AppSettings { VideoEngine = VideoEngineKind.BuiltIn };
        settings.Obs.Host = "192.168.1.30";
        settings.Relay.LanPublisherAddress = "studio-pc";

        Assert.Equal(["studio-pc"], LanIngest.OtherPcNames(settings));
    }

    [Fact]
    public void AllAddresses_TrueOnlyWhenNoNameNeedsLookingUp()
    {
        Assert.True(LanIngest.AllAddresses([]));
        Assert.True(LanIngest.AllAddresses(["192.168.1.30", "10.0.0.5"]));
        Assert.False(LanIngest.AllAddresses(["192.168.1.30", "studio-pc"]));
        Assert.False(LanIngest.AllAddresses(["192.168.1.30", "fe80::1"]));
    }

    [Fact]
    public void AllowedRanges_ThisPcPlusEachAddressOfTheOtherPcTheRelayListensFor()
    {
        Assert.Equal(["127.0.0.1/32", "::1/128"], LanIngest.AllowedRanges([]));
        Assert.Equal(
            ["127.0.0.1/32", "::1/128", "192.168.1.30/32"],
            LanIngest.AllowedRanges([IPAddress.Parse("192.168.1.30"), IPAddress.Parse("fe80::1")]));
    }

    [Fact]
    public async Task LookUpAsync_TypedAddressesNeedNoLookup()
    {
        var resolver = new Resolver();

        var lookup = await LanIngest.LookUpAsync(["192.168.1.30", "10.0.0.5"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Empty(resolver.Names);
        Assert.Equal([IPAddress.Parse("10.0.0.5"), IPAddress.Parse("192.168.1.30")], lookup.Addresses);
        Assert.Empty(lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_ATypedIPv6AddressIsNotLetIn()
    {
        var resolver = new Resolver();

        var lookup = await LanIngest.LookUpAsync(["fe80::1", "192.168.1.30"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Empty(resolver.Names);
        Assert.Equal([IPAddress.Parse("192.168.1.30")], lookup.Addresses);
        Assert.Equal(["fe80::1"], lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_KeepsUsableAddressesOnceInAFixedOrder()
    {
        var resolver = new Resolver
        {
            ["studio-pc"] = ["fe80::9", "192.168.1.40", "127.0.0.1", "::1", "224.0.0.251", "192.168.1.30", "::ffff:192.168.1.30", "192.168.1.40"],
        };

        var lookup = await LanIngest.LookUpAsync(["192.168.1.30", "studio-pc"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(["192.168.1.30", "192.168.1.40"], lookup.Addresses.Select(a => a.ToString()));
        Assert.Empty(lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_ANameWithOnlyIPv6AddressesIsNotFound()
    {
        var resolver = new Resolver { ["studio-pc"] = ["fe80::9", "2001:db8::7"] };

        var lookup = await LanIngest.LookUpAsync(["studio-pc"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Empty(lookup.Addresses);
        Assert.Equal(["studio-pc"], lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_SortsAddressesByTheirNumbers()
    {
        var resolver = new Resolver { ["studio-pc"] = ["192.168.1.100", "10.0.0.2", "192.168.1.9"] };

        var lookup = await LanIngest.LookUpAsync(["studio-pc"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(["10.0.0.2", "192.168.1.9", "192.168.1.100"], lookup.Addresses.Select(a => a.ToString()));
    }

    [Fact]
    public async Task LookUpAsync_LooksUpANameWithoutItsTrailingDot()
    {
        var resolver = new Resolver { ["studio-pc.local"] = ["192.168.1.30"] };

        var lookup = await LanIngest.LookUpAsync(["studio-pc.local."], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(["studio-pc.local"], resolver.Names);
        Assert.Equal([IPAddress.Parse("192.168.1.30")], lookup.Addresses);
    }

    [Fact]
    public async Task LookUpAsync_NamesWindowsCantFindAreListed()
    {
        var resolver = new Resolver { ["studio-pc"] = ["192.168.1.30"], ["loop-pc"] = ["127.0.0.1"] };

        var lookup = await LanIngest.LookUpAsync(["missing-pc", "studio-pc", "loop-pc", "my pc"], resolver.ResolveAsync, Timeout, TestContext.Current.CancellationToken);

        Assert.Equal([IPAddress.Parse("192.168.1.30")], lookup.Addresses);
        Assert.Equal(["missing-pc", "loop-pc", "my pc"], lookup.NotFound);
        Assert.DoesNotContain("my pc", resolver.Names);
    }

    [Fact]
    public async Task LookUpAsync_ANameThatBreaksTheLookupIsNotFound()
    {
        Task<IPAddress[]> Broken(string name, CancellationToken token) => Task.FromException<IPAddress[]>(new ArgumentException("bad name"));

        var lookup = await LanIngest.LookUpAsync(["studio-pc"], Broken, Timeout, TestContext.Current.CancellationToken);

        Assert.Empty(lookup.Addresses);
        Assert.Equal(["studio-pc"], lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_GivesUpOnASlowLookup()
    {
        var never = new TaskCompletionSource<IPAddress[]>();
        Task<IPAddress[]> Slow(string name, CancellationToken token) => never.Task;

        var lookup = await LanIngest.LookUpAsync(["studio-pc"], Slow, TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);

        Assert.Equal(["studio-pc"], lookup.NotFound);
    }

    [Fact]
    public async Task LookUpAsync_StopsWhenStreamStudioStops()
    {
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        var never = new TaskCompletionSource<IPAddress[]>();
        Task<IPAddress[]> Slow(string name, CancellationToken token) => never.Task;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LanIngest.LookUpAsync(["studio-pc"], Slow, Timeout, stopped.Token));
    }

    [Fact]
    public void LookupComparison_UsesTheAddressesOnly()
    {
        var first = new LanLookup([IPAddress.Parse("192.168.1.30")], []);

        Assert.True(first.SameAddresses(new LanLookup([IPAddress.Parse("192.168.1.30")], ["missing-pc"])));
        Assert.False(first.SameAddresses(new LanLookup([IPAddress.Parse("192.168.1.31")], [])));
        Assert.False(first.SameAddresses(LanLookup.None));
    }

    [Theory]
    [InlineData("192.168.1.10", 1935, "rtmp://192.168.1.10:1935")]
    [InlineData("fe80::5", 19600, "rtmp://[fe80::5]:19600")]
    public void ServerUrl_IsWhatObsOnTheOtherPcUses(string local, int port, string expected) =>
        Assert.Equal(expected, LanIngest.ServerUrl(IPAddress.Parse(local), port));

    [Fact]
    public void Describe_NoOtherPcYet_AsksForItsName()
    {
        var route = new Route("192.168.1.10");

        var status = LanIngest.Describe([], LanLookup.None, lookedUp: true, 1935, route.Toward);

        Assert.Equal(new LanIngestStatus(true, "rtmp://192.168.1.10:1935", false, LanIngest.NoOtherPcMessage), status);
        Assert.Equal(new IPAddress?[] { null }, route.Questions);
    }

    [Fact]
    public void Describe_BeforeTheFirstLookup_SaysItsLooking()
    {
        var status = LanIngest.Describe(["studio-pc"], LanLookup.None, lookedUp: false, 1935, new Route("192.168.1.10").Toward);

        Assert.Equal(LanIngest.LookingMessage, status.Message);
        Assert.False(status.OtherPcFound);
        Assert.True(status.Listening);
    }

    [Fact]
    public void Describe_Found_AsksWindowsForTheRouteTowardTheOtherPc()
    {
        var route = new Route("192.168.1.10");
        var lookup = new LanLookup([IPAddress.Parse("192.168.1.30")], []);

        var status = LanIngest.Describe(["192.168.1.30"], lookup, lookedUp: false, 1935, route.Toward);

        Assert.Equal(new LanIngestStatus(true, "rtmp://192.168.1.10:1935", true, LanIngest.FoundMessage), status);
        Assert.Equal([IPAddress.Parse("192.168.1.30")], route.Questions);
    }

    [Fact]
    public void Describe_OnlyAnIPv6Address_AsksForTheWayOutside()
    {
        var route = new Route("192.168.1.10");
        var lookup = new LanLookup([IPAddress.Parse("fe80::9")], []);

        var status = LanIngest.Describe(["studio-pc"], lookup, lookedUp: true, 1935, route.Toward);

        Assert.Equal("rtmp://192.168.1.10:1935", status.ServerUrl);
        Assert.Equal(new IPAddress?[] { null }, route.Questions);
    }

    [Fact]
    public void Describe_NoRouteTowardTheOtherPc_FallsBackToTheWayOutside()
    {
        var route = new Route("192.168.1.10") { NoRouteTo = IPAddress.Parse("192.168.1.30") };
        var lookup = new LanLookup([IPAddress.Parse("192.168.1.30")], []);

        var status = LanIngest.Describe(["192.168.1.30"], lookup, lookedUp: true, 1935, route.Toward);

        Assert.Equal("rtmp://192.168.1.10:1935", status.ServerUrl);
        Assert.Equal(new IPAddress?[] { IPAddress.Parse("192.168.1.30"), null }, route.Questions);
    }

    [Fact]
    public void Describe_NameNotFound_SaysWhichOne()
    {
        var lookup = new LanLookup([IPAddress.Parse("192.168.1.30")], ["studio-pc"]);

        var status = LanIngest.Describe(["192.168.1.30", "studio-pc"], lookup, lookedUp: true, 1935, new Route("192.168.1.10").Toward);

        Assert.Equal(LanIngest.NotFoundMessage("studio-pc"), status.Message);
        Assert.True(status.OtherPcFound);
    }

    [Fact]
    public void Describe_ThisPcHasNoHomeNetworkAddress_SaysSoAndGivesNoServer()
    {
        var lookup = new LanLookup([IPAddress.Parse("192.168.1.30")], []);

        var status = LanIngest.Describe(["192.168.1.30"], lookup, lookedUp: true, 1935, _ => null);

        Assert.Equal(new LanIngestStatus(true, null, true, LanIngest.NoAddressMessage), status);
    }

    [Fact]
    public void Messages_UsePlainWords()
    {
        string[] messages =
        [
            LanIngest.NoOtherPcMessage, LanIngest.FoundMessage, LanIngest.LookingMessage, LanIngest.NoAddressMessage,
            LanIngest.SecurityNote, LanIngest.NotFoundMessage("studio-pc"), LanIngest.NotFoundMessage("fe80::1"),
        ];

        foreach (var message in messages)
        {
            foreach (var jargon in new[] { "RTMP", "TLS", "SSL", "certificate", "IP ", "MediaMTX", "publisher", "ingest", "encrypt" })
            {
                Assert.DoesNotContain(jargon, message, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Contains("secure connection", LanIngest.SecurityNote, StringComparison.Ordinal);
        Assert.Contains("network you trust", LanIngest.SecurityNote, StringComparison.Ordinal);
        // Browser sources' addresses cross her network too when Stream Studio controls OBS on her other PC.
        Assert.Contains("browser sources", LanIngest.SecurityNote, StringComparison.Ordinal);
        Assert.Contains("Streamlabs widget links", LanIngest.SecurityNote, StringComparison.Ordinal);
        Assert.Contains("“studio-pc”", LanIngest.NotFoundMessage("studio-pc"), StringComparison.Ordinal);
        Assert.Contains("192.168.1.20", LanIngest.NotFoundMessage("fe80::1"), StringComparison.Ordinal);
    }

    /// <summary>A made-up name lookup: names and the addresses Windows would return.</summary>
    private sealed class Resolver : Dictionary<string, string[]>
    {
        public Resolver() : base(StringComparer.OrdinalIgnoreCase) { }

        public List<string> Names { get; } = [];

        public Task<IPAddress[]> ResolveAsync(string name, CancellationToken cancellationToken)
        {
            Names.Add(name);
            return TryGetValue(name, out var addresses)
                ? Task.FromResult(addresses.Select(IPAddress.Parse).ToArray())
                : Task.FromException<IPAddress[]>(new SocketException(11001));
        }
    }

    /// <summary>Windows' answer to "which of this PC's addresses leads there", without asking Windows.</summary>
    private sealed class Route(string local)
    {
        public List<IPAddress?> Questions { get; } = [];
        public IPAddress? NoRouteTo { get; init; }

        public IPAddress? Toward(IPAddress? remote)
        {
            Questions.Add(remote);
            return remote is not null && remote.Equals(NoRouteTo) ? null : IPAddress.Parse(local);
        }
    }
}
