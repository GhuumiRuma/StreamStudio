using System.Security.Cryptography;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// Platforms with a secure connection: Windows checks the server before FFmpeg sends anything, FFmpeg checks it again,
/// and when it can't be trusted her key isn't sent, Go Live says so in plain words, and Stream Studio keeps trying. It
/// never falls back to a connection that isn't secure. Everything here is made up: nothing connects anywhere.
/// </summary>
public sealed class RelaySecureConnectionTests
{
    private const string TwitchServer = "rtmps://ingest.example.live-video.net/app";
    private const string Key = "live_000000_synthetic";
    private const string RootsFile = @"C:\fake\roots.pem";
    private const string OtherRootsFile = @"C:\fake\other-roots.pem";
    private const string TrustedListUnavailable = "Couldn't make a secure connection to Twitch, so your stream key wasn't sent. Stream Studio keeps trying. If this doesn't clear up in a minute, close Stream Studio and open it again.";
    private static readonly byte[] MadeUpRoot = "made-up root"u8.ToArray();

    [Fact]
    public async Task CertificateRejected_SendsNothing_SaysSoInPlainWords_AndKeepsTrying()
    {
        var check = new FakeSecureCheck { Result = new(SecureConnectionOutcome.CertificateRejected, Detail: "The certificate chain was issued by an authority that is not trusted") };
        var fx = Create(TwitchSettings(), check, new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        var status = TwitchStatus(fx);
        Assert.Empty(fx.Launcher.DestinationProcesses);
        Assert.Equal("Couldn't make a secure connection to Twitch, so your stream key wasn't sent. Check that your PC's date and time are right, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.", status.LastError);
        Assert.Equal("Windows didn't trust the server's certificate: The certificate chain was issued by an authority that is not trusted.", status.LastErrorDetail);
        Assert.Equal(2, (int)Math.Round((status.NextRetryAt!.Value - fx.Time.GetUtcNow()).TotalSeconds));
        Assert.Equal(("ingest.example.live-video.net", 443), Assert.Single(check.Calls));
        AssertKeyNowhere(fx, status);

        check.Result = new(SecureConnectionOutcome.Ok);
        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForConnectingProcessAsync("twitch");

        var process = Assert.Single(fx.Launcher.DestinationProcesses);
        AssertChecksCertificates(process.Arguments);
        Assert.True(process.SendsToKey(Key));
        Assert.Equal(2, check.Calls.Count);
    }

    [Fact]
    public async Task CertificateRejected_WhenThePcsClockLooksWrong_SaysToCheckTheDateAndTime()
    {
        var check = new FakeSecureCheck { Result = new(SecureConnectionOutcome.CertificateRejected, ClockLooksWrong: true) };
        var fx = Create(TwitchSettings(), check, new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        var status = TwitchStatus(fx);
        Assert.Equal("Couldn't make a secure connection to Twitch, so your stream key wasn't sent. Your PC's date or time may be wrong: check them in Windows Settings → Time & language. Stream Studio keeps trying.", status.LastError);
        Assert.Equal("Windows didn't trust the server's certificate: no reason given.", status.LastErrorDetail);
        Assert.Empty(fx.Launcher.DestinationProcesses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenWindowsCantTell_FfmpegStillStarts_AndChecksTheCertificateItself(bool checkThrows)
    {
        var check = new FakeSecureCheck
        {
            Result = new(SecureConnectionOutcome.Unreachable),
            Throw = checkThrows ? new InvalidOperationException("synthetic failure") : null,
        };
        var fx = Create(TwitchSettings(), check, new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("twitch");

        AssertChecksCertificates(Assert.Single(fx.Launcher.DestinationProcesses).Arguments);
        Assert.Single(check.Calls);
    }

    [Fact]
    public async Task ServerWithoutASecureConnection_LikeTikToks_IsSentAsBefore_WithoutAnyCheck()
    {
        var check = new FakeSecureCheck();
        var roots = new FakeTrustedRoots(RootsFile);
        var fx = RelayTestFixture.Create(RelayTestFixture.OneDestination(DestinationMode.Copy), secureCheck: check, trustedRoots: roots);
        fx.Secrets.Set(SecretNames.DestinationKey("tiktok"), "tiktok-synthetic");

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        var process = Assert.Single(fx.Launcher.DestinationProcesses);
        Assert.DoesNotContain("-tls_verify", process.Arguments);
        Assert.DoesNotContain("-ca_file", process.Arguments);
        Assert.StartsWith("rtmp://example/live", process.Arguments[^1], StringComparison.Ordinal);
        Assert.True(process.SendsToKey("tiktok-synthetic"));
        Assert.Empty(check.Calls);
        Assert.Equal(0, roots.Refreshes);
    }

    [Fact]
    public async Task SwitchingToTheSecureServerWhileLive_KeepsSayingTheStreamIsntSecure_UntilApplyNow()
    {
        const string plain = "rtmp://live.twitch.tv/app";
        var settings = RelayTestFixture.DefaultSettings(s =>
            s.Destinations = [new() { Id = "twitch", Kind = DestinationKind.Twitch, DisplayName = "Twitch", Enabled = true, ServerUrl = plain, Mode = DestinationMode.Copy }]);
        var fx = Create(settings, new FakeSecureCheck(), new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("twitch");
        Assert.False(TwitchStatus(fx).Secure);

        // "Use the secure server" while live only saves it: the running connection keeps its server.
        var secure = DestinationUrl.CheckSecurity(plain, DestinationKind.Twitch).SecureServer!;
        fx.Settings.Update(s => s.Destinations.Single().ServerUrl = secure);
        var running = TwitchStatus(fx);
        Assert.False(running.Secure);
        Assert.True(running.PendingChanges);
        Assert.Equal(new ServerSecurity(false, DestinationUrl.StillNotSecureWarning, null), DestinationUrl.CheckSecurity(secure, DestinationKind.Twitch, running.Secure));
        Assert.StartsWith(plain + "/", Assert.Single(fx.Launcher.DestinationProcesses).Arguments[^1], StringComparison.Ordinal);

        await fx.Engine.ApplyNowAsync("twitch", TestContext.Current.CancellationToken);
        await fx.WaitForConnectingProcessAsync("twitch", processCount: 2);
        await fx.WaitForAsync(() => TwitchStatus(fx).Secure == true);

        var applied = TwitchStatus(fx);
        Assert.False(applied.PendingChanges);
        Assert.Equal(new ServerSecurity(true, null, null), DestinationUrl.CheckSecurity(secure, DestinationKind.Twitch, applied.Secure));
        AssertChecksCertificates(fx.Launcher.DestinationProcesses[^1].Arguments);
    }

    [Fact]
    public async Task EveryStart_UsesTheTrustedListAsItIsThen_SoARootWindowsJustFetchedIsUsed()
    {
        var roots = new FakeTrustedRoots(RootsFile);
        var fx = Create(TwitchSettings(), new FakeSecureCheck(), roots);

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("twitch");
        var first = roots.Refreshes;
        roots.ListPath = OtherRootsFile;
        FailProcess(fx.Launcher.DestinationProcesses[^1], "connection reset by peer");
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);
        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForConnectingProcessAsync("twitch", processCount: 2);

        // Right before every start, never earlier when the plan is made.
        Assert.Equal(1, first);
        Assert.Equal(2, roots.Refreshes);
        AssertChecksCertificates(fx.Launcher.DestinationProcesses[0].Arguments);
        AssertChecksCertificates(fx.Launcher.DestinationProcesses[1].Arguments, OtherRootsFile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutACurrentTrustedList_FfmpegIsntStarted_GoLiveSaysSo_AndItStartsOnceThereIsOne(bool refreshThrows)
    {
        var check = new FakeSecureCheck();
        var roots = new FakeTrustedRoots(RootsFile);
        void Lose()
        {
            if (refreshThrows) roots.Throw = new IOException("synthetic failure");
            else roots.ListPath = null;
        }

        Lose();
        var fx = Create(TwitchSettings(), check, roots);

        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        var status = TwitchStatus(fx);
        Assert.Empty(fx.Launcher.DestinationProcesses);
        Assert.Equal(TrustedListUnavailable, status.LastError);
        Assert.Equal(2, (int)Math.Round((status.NextRetryAt!.Value - fx.Time.GetUtcNow()).TotalSeconds));
        Assert.Single(check.Calls);
        AssertKeyNowhere(fx, status);

        // The list is ready again: FFmpeg starts, checking against it.
        roots.Throw = null;
        roots.ListPath = RootsFile;
        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForConnectingProcessAsync("twitch");
        AssertChecksCertificates(Assert.Single(fx.Launcher.DestinationProcesses).Arguments);

        // Gone again before the next start: the list from before isn't reused, and FFmpeg isn't started.
        Lose();
        FailProcess(fx.Launcher.DestinationProcesses[^1], "connection reset by peer");
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);
        fx.Time.Advance(TimeSpan.FromSeconds(5));
        await fx.WaitForAsync(() => TwitchStatus(fx) is { Phase: DestinationPhase.Retrying, Attempt: 3 });

        Assert.Equal(TrustedListUnavailable, TwitchStatus(fx).LastError);
        Assert.Single(fx.Launcher.DestinationProcesses);
        AssertKeyNowhere(fx, TwitchStatus(fx));
    }

    // FFmpeg always gets Stream Studio's list: without one, GnuTLS would pick Windows' roots itself, including ones Windows
    // distrusts or doesn't allow for websites. So when the list can't be made from Windows' current one, nothing starts.
    [Theory]
    [InlineData("no roots", false)]
    [InlineData("unreadable", false)]
    [InlineData("unreadable", true)]
    [InlineData("unexpected", false)]
    public async Task WhenWindowsListCantBeMadeIntoTheTrustedList_FfmpegIsntStarted_NotEvenWithAnOlderList_AndGoLiveSaysSo(string problem, bool olderList)
    {
        IReadOnlyList<byte[]> ReadRoots(DateTime utcNow) => problem switch
        {
            "no roots" => [],
            "unreadable" => throw new CryptographicException("synthetic failure"),
            _ => throw new InvalidOperationException("synthetic failure"),
        };

        var root = RelayTestFixture.NewRoot();
        var paths = AppPaths.ForRoot(root);
        var list = Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName);
        if (olderList)
        {
            Directory.CreateDirectory(paths.RuntimeDir);
            File.WriteAllText(list, "an older list\n");
        }

        var fx = CreateWithWindowsList(root, ReadRoots);
        try
        {
            await fx.StartLiveAsync();
            await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

            var status = TwitchStatus(fx);
            Assert.Empty(fx.Launcher.DestinationProcesses);
            Assert.Equal(TrustedListUnavailable, status.LastError);
            AssertKeyNowhere(fx, status);

            // It keeps trying, and still starts nothing.
            await fx.WaitForAsync(() => TwitchStatus(fx) is { Phase: DestinationPhase.Retrying, Attempt: 2 });
            Assert.Empty(fx.Launcher.DestinationProcesses);
            Assert.Equal(TrustedListUnavailable, TwitchStatus(fx).LastError);
            Assert.Equal(olderList, File.Exists(list));
        }
        finally
        {
            await StopAndDeleteAsync(fx, root);
        }
    }

    [Fact]
    public async Task WhenTheAppsFolderNameHasOtherCharacters_FfmpegGetsTheListByName_AndRunsInItsFolder()
    {
        var root = RelayTestFixture.NewRoot("ss-relay-engine-é-");
        var fx = CreateWithWindowsList(root, _ => [MadeUpRoot]);
        try
        {
            await fx.StartLiveAsync();
            await fx.WaitForConnectingProcessAsync("twitch");

            var process = Assert.Single(fx.Launcher.DestinationProcesses);
            AssertChecksCertificates(process.Arguments, WindowsTrustedRootsFile.FileName);
            Assert.Equal(fx.Paths.RuntimeDir, process.WorkingDirectory);
            Assert.True(File.Exists(Path.Combine(fx.Paths.RuntimeDir, WindowsTrustedRootsFile.FileName)));
            Assert.True(process.SendsToKey(Key));
        }
        finally
        {
            await StopAndDeleteAsync(fx, root);
        }
    }

    [Fact]
    public async Task ATrustedListFfmpegCouldntOpen_IsntGivenToIt_AndFfmpegIsntStarted()
    {
        // GnuTLS opens the list with the ANSI file functions: other characters, and not in FFmpeg's folder.
        var fx = Create(TwitchSettings(), new FakeSecureCheck(), new FakeTrustedRoots(@"C:\fake\é\roots.pem"));

        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        var status = TwitchStatus(fx);
        Assert.Empty(fx.Launcher.DestinationProcesses);
        Assert.Equal(TrustedListUnavailable, status.LastError);
        AssertKeyNowhere(fx, status);
    }

    [Fact]
    public async Task SecureConnectionBreaksDownRightAway_SaysSoAndWhatToTry()
    {
        var fx = Create(TwitchSettings(), new FakeSecureCheck(), new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("twitch");
        FailProcess(fx.Launcher.DestinationProcesses[^1], "[tls @ 000001e0c0a3f2c0] Error in the pull function.");
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        Assert.Equal("Couldn't make a secure connection to Twitch. Check Twitch's server address under Advanced on Go Live, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.", TwitchStatus(fx).LastError);
    }

    [Fact]
    public async Task FfmpegRefusesTheCertificate_SaysTheKeyWasntSent_AndKeepsFfmpegsReasonWithoutTheKey()
    {
        var fx = Create(TwitchSettings(), new FakeSecureCheck(), new FakeTrustedRoots(RootsFile));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("twitch");
        var process = fx.Launcher.DestinationProcesses[^1];
        process.PushStdErr("[tls @ 000001e0c0a3f2c0] Peer certificate failed verification");
        process.PushStdErr($"[out#0/flv @ 000001e0c0a40000] Error opening output {TwitchServer}/{Key}: I/O error");
        process.TriggerExit(-5);
        await fx.WaitForDestinationAsync("twitch", DestinationPhase.Retrying);

        var status = TwitchStatus(fx);
        Assert.Equal("Couldn't make a secure connection to Twitch, so your stream key wasn't sent. Check that your PC's date and time are right, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.", status.LastError);
        Assert.Equal("[tls @ 000001e0c0a3f2c0] Peer certificate failed verification", status.LastErrorDetail);
        AssertKeyNowhere(fx, status);
    }

    [Theory]
    [InlineData(DestinationMode.Copy, null)]
    [InlineData(DestinationMode.Vertical, null)]
    [InlineData(DestinationMode.Vertical, VideoEngineKind.BuiltIn)]
    public async Task CustomSecureServer_IsCheckedOnItsOwnPort_InEveryMode(DestinationMode mode, VideoEngineKind? engine)
    {
        var check = new FakeSecureCheck();
        var fx = RelayTestFixture.Create(CustomSettings(mode, s => s.VideoEngine = engine), secureCheck: check, trustedRoots: new FakeTrustedRoots(RootsFile));
        fx.Secrets.Set(SecretNames.DestinationKey("custom"), "custom-synthetic-key");

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("custom");

        var process = Assert.Single(fx.Launcher.DestinationProcesses);
        AssertChecksCertificates(process.Arguments);
        Assert.True(process.SendsToKey("custom-synthetic-key"));
        Assert.Equal(("live.example.com", 4443), Assert.Single(check.Calls));
        // The normal picture, its middle re-encoded, or the built-in engine's own vertical picture forwarded as it is.
        var input = process.Arguments[process.Arguments.ToList().IndexOf("-i") + 1];
        Assert.Contains(engine == VideoEngineKind.BuiltIn ? "/vertical?" : "/live?", input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SwitchingToTheCpu_KeepsCheckingCertificates()
    {
        var check = new FakeSecureCheck();
        var fx = RelayTestFixture.Create(CustomSettings(DestinationMode.Vertical), secureCheck: check, trustedRoots: new FakeTrustedRoots(RootsFile));
        // Before the encoder change: it starts a background encoder check, which would otherwise find no NVENC.
        fx.Launcher.EncoderProbeExitCodes["h264_nvenc"] = 0;
        fx.Settings.Update(s => s.Relay.Encoder = EncoderPreference.Nvenc);
        fx.Secrets.Set(SecretNames.DestinationKey("custom"), "custom-synthetic-key");

        await fx.StartLiveAsync();
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 1);
        Assert.Contains("h264_nvenc", fx.Launcher.DestinationProcesses[0].Arguments);
        FailProcess(fx.Launcher.DestinationProcesses[0], "Cannot load nvcuda.dll");
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        var cpu = fx.Launcher.DestinationProcesses[1].Arguments;
        Assert.Contains("libx264", cpu);
        AssertChecksCertificates(cpu);
        Assert.Equal(2, check.Calls.Count);
    }

    private static AppSettings TwitchSettings() => RelayTestFixture.DefaultSettings(s =>
        s.Destinations = [new() { Id = "twitch", Kind = DestinationKind.Twitch, DisplayName = "Twitch", Enabled = true, ServerUrl = TwitchServer, Mode = DestinationMode.Copy }]);

    private static AppSettings CustomSettings(DestinationMode mode, Action<AppSettings>? mutate = null) => RelayTestFixture.DefaultSettings(s =>
    {
        s.Destinations = [new() { Id = "custom", Kind = DestinationKind.Custom, DisplayName = "My server", Enabled = true, ServerUrl = "rtmps://live.example.com:4443/app", Mode = mode }];
        mutate?.Invoke(s);
    });

    private static RelayTestFixture Create(AppSettings settings, FakeSecureCheck check, FakeTrustedRoots roots)
    {
        var fx = RelayTestFixture.Create(settings, secureCheck: check, trustedRoots: roots);
        fx.Secrets.Set(SecretNames.DestinationKey("twitch"), Key);
        return fx;
    }

    // The app's own list maker, with Windows' list read by readRoots, keeping its files where the relay keeps its own (as in the app).
    private static RelayTestFixture CreateWithWindowsList(string root, Func<DateTime, IReadOnlyList<byte[]>> readRoots)
    {
        var roots = new WindowsTrustedRootsFile(AppPaths.ForRoot(root), new ListLogger<WindowsTrustedRootsFile>(), readRoots);
        var fx = RelayTestFixture.Create(TwitchSettings(), secureCheck: new FakeSecureCheck(), trustedRoots: roots, root: root);
        fx.Secrets.Set(SecretNames.DestinationKey("twitch"), Key);
        return fx;
    }

    private static async Task StopAndDeleteAsync(RelayTestFixture fx, string root)
    {
        await fx.Engine.StopAsync(TestContext.Current.CancellationToken);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private static DestinationStatus TwitchStatus(RelayTestFixture fx) => fx.Engine.Status.Destinations.Single(d => d.Id == "twitch");

    private static void FailProcess(FakeChildProcess process, string line)
    {
        process.PushStdErr(line);
        process.TriggerExit(1);
    }

    /// <summary>FFmpeg checks the platform's certificate against the list Stream Studio keeps, and only for the platform's address.</summary>
    private static void AssertChecksCertificates(IReadOnlyList<string> arguments, string roots = RootsFile)
    {
        var args = arguments.ToList();
        var verify = args.IndexOf("-tls_verify");
        Assert.True(verify > args.IndexOf("-i"), "Certificate checking belongs to the platform's address, not to the relay on this PC.");
        Assert.Equal("1", args[verify + 1]);
        Assert.Single(args, a => a == "-tls_verify");
        Assert.Single(args, a => a == "-ca_file");
        Assert.Equal(verify + 2, args.IndexOf("-ca_file"));
        Assert.Equal(roots, args[verify + 3]);
        Assert.StartsWith("rtmps://", args[^1], StringComparison.Ordinal);
    }

    private static void AssertKeyNowhere(RelayTestFixture fx, DestinationStatus status)
    {
        Assert.DoesNotContain(Key, status.LastError ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, status.LastErrorDetail ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Logger.Events, e => e.Contains(Key, StringComparison.Ordinal));
    }
}
