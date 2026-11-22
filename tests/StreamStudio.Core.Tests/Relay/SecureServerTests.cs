using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// Secure connections to the platforms: which server addresses are secure, the warning and one-click switch for ones
/// that aren't, FFmpeg's certificate options, and the plain words when a secure connection fails. Synthetic values only.
/// </summary>
public sealed class SecureServerTests
{
    private const string RootsFile = @"C:\StreamStudioTest\runtime\trusted-roots.pem";
    private const string Reader = "rtmp://127.0.0.1:19600/live?user=relay&pass=reader-synthetic";

    [Theory]
    [InlineData("rtmps://ingest.global-contribute.live-video.net/app", DestinationKind.Twitch)]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", DestinationKind.YouTube)]
    [InlineData("RTMPS://A.RTMPS.YOUTUBE.COM:443/live2", DestinationKind.YouTube)]
    [InlineData("rtmps://fa723fc1b171.global-contribute.live-video.net/app", DestinationKind.Kick)]
    [InlineData("rtmps://my.server.example:4443/live", DestinationKind.Custom)]
    [InlineData("rtmps://push.tiktok.example/live", DestinationKind.TikTok)]
    public void Secure_addresses_need_no_warning(string server, DestinationKind kind)
    {
        Assert.Equal(new ServerSecurity(true, null, null), DestinationUrl.CheckSecurity(server, kind));
    }

    [Theory]
    [InlineData("rtmp://live.twitch.tv/app", DestinationKind.Twitch, DestinationSettings.TwitchDefaultServer)]
    [InlineData("rtmp://live-fra.twitch.tv/app", DestinationKind.Twitch, DestinationSettings.TwitchDefaultServer)]
    [InlineData("rtmp://live.twitch.tv/app", DestinationKind.Custom, DestinationSettings.TwitchDefaultServer)]
    [InlineData("\"rtmp://live.twitch.tv/app\"", DestinationKind.Twitch, DestinationSettings.TwitchDefaultServer)]
    [InlineData("rtmp://x.global-contribute.live-video.net:1935/app/", DestinationKind.Twitch, "rtmps://x.global-contribute.live-video.net/app")]
    [InlineData("rtmp://fa723fc1b171.global-contribute.live-video.net/app", DestinationKind.Kick, "rtmps://fa723fc1b171.global-contribute.live-video.net/app")]
    [InlineData("rtmp://a.rtmp.youtube.com/live2", DestinationKind.YouTube, DestinationSettings.YouTubeDefaultServer)]
    [InlineData("rtmp://b.rtmp.youtube.com/live2?backup=1", DestinationKind.YouTube, "rtmps://b.rtmps.youtube.com/live2?backup=1")]
    [InlineData("rtmp://A.RTMP.YOUTUBE.COM/live2", DestinationKind.Custom, DestinationSettings.YouTubeDefaultServer)]
    [InlineData("rtmp://x.rtmp.youtube.com/live2", DestinationKind.YouTube, DestinationSettings.YouTubeDefaultServer)]
    [InlineData("rtmp://ingest.example.com/app", DestinationKind.Twitch, DestinationSettings.TwitchDefaultServer)]
    [InlineData("rtmp://ingest.example.com/live2", DestinationKind.YouTube, DestinationSettings.YouTubeDefaultServer)]
    public void Plain_addresses_of_platforms_with_a_secure_one_warn_and_offer_it(string server, DestinationKind kind, string secure)
    {
        var result = DestinationUrl.CheckSecurity(server, kind);

        Assert.Equal(new ServerSecurity(false, DestinationUrl.NotSecureWarning, secure), result);
        // The one-click switch is itself secure, and Stream Studio accepts it.
        Assert.True(DestinationUrl.CheckSecurity(secure, kind).IsSecure);
        Assert.True(DestinationUrl.Build(secure, "synthetic-key").Success);
    }

    [Fact]
    public void Kick_warns_about_a_plain_address_even_without_a_known_secure_one()
    {
        Assert.Equal(new ServerSecurity(false, DestinationUrl.NotSecureWarning, null), DestinationUrl.CheckSecurity("rtmp://ingest.example.com/app", DestinationKind.Kick));
    }

    [Theory]
    [InlineData("rtmp://push-rtmp.tiktok.example/game/", DestinationKind.TikTok)]
    [InlineData("rtmp://push.example.com/live", DestinationKind.TikTok)]
    [InlineData("rtmp://127.0.0.1:19600/live", DestinationKind.Twitch)]
    [InlineData("rtmp://localhost/live", DestinationKind.YouTube)]
    [InlineData("rtmp://[::1]:1935/live", DestinationKind.Twitch)]
    [InlineData("rtmp://192.168.1.50/live", DestinationKind.Custom)]
    [InlineData("rtmp://10.0.0.5:1935/live", DestinationKind.Custom)]
    [InlineData("rtmp://172.16.4.2/live", DestinationKind.Custom)]
    [InlineData("rtmp://172.31.255.1/live", DestinationKind.Custom)]
    [InlineData("rtmp://169.254.10.20/live", DestinationKind.Custom)]
    [InlineData("rtmp://[fe80::1]/live", DestinationKind.Custom)]
    [InlineData("rtmp://[fd12:3456:789a::1]/live", DestinationKind.Custom)]
    [InlineData("rtmp://[::ffff:192.168.1.5]/live", DestinationKind.Custom)]
    [InlineData("rtmp://mediabox/live", DestinationKind.Custom)]
    [InlineData("rtmp://nas.local/live", DestinationKind.Custom)]
    [InlineData("rtmp://NAS.LAN:1935/live", DestinationKind.Custom)]
    [InlineData("", DestinationKind.Twitch)]
    [InlineData("   ", DestinationKind.Kick)]
    [InlineData(null, DestinationKind.YouTube)]
    [InlineData("not a server", DestinationKind.Twitch)]
    [InlineData("http://live.twitch.tv/app", DestinationKind.Twitch)]
    public void No_warning_for_TikTok_this_PC_the_home_network_or_unusable_text(string? server, DestinationKind kind)
    {
        Assert.Equal(new ServerSecurity(false, null, null), DestinationUrl.CheckSecurity(server, kind));
    }

    [Theory]
    [InlineData("rtmp://ingest.example.com/live")]
    [InlineData("rtmp://ingest.example.com:1935/live?backup=1")]
    [InlineData("RTMP://INGEST.EXAMPLE.COM/live")]
    [InlineData("rtmp://8.8.8.8/live")]
    [InlineData("rtmp://172.15.0.1/live")]
    [InlineData("rtmp://172.32.0.1/live")]
    [InlineData("rtmp://192.169.1.1/live")]
    [InlineData("rtmp://11.0.0.1/live")]
    [InlineData("rtmp://[2001:db8::1]/live")]
    [InlineData("rtmp://[::ffff:8.8.8.8]/live")]
    [InlineData("rtmp://192.168.1.50.example.com/live")]
    [InlineData("rtmp://nas.local.example.com/live")]
    public void A_custom_server_outside_the_home_network_warns_when_it_isnt_secure_with_nothing_to_switch_to(string server)
    {
        Assert.Equal(new ServerSecurity(false, DestinationUrl.NotSecureWarning, null), DestinationUrl.CheckSecurity(server, DestinationKind.Custom));
    }

    [Fact]
    public void The_warnings_use_plain_words()
    {
        Assert.Equal("This server isn't secure. People on the same network could see your stream key.", DestinationUrl.NotSecureWarning);
        Assert.Equal("Your stream still uses the server that isn't secure. Press Apply now to switch to the secure one.", DestinationUrl.StillNotSecureWarning);
        Assert.Equal("Remove the user name and password from the server address (the part before the @): Stream Studio can't keep the connection secure with them in it.", DestinationUrl.NameAndPasswordWarning);
        foreach (var warning in new[] { DestinationUrl.NotSecureWarning, DestinationUrl.StillNotSecureWarning, DestinationUrl.NameAndPasswordWarning })
        {
            Assert.DoesNotContain("RTMP", warning, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TLS", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("certificate", warning, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("rtmps://user:pass@ingest.example.com/app")]
    [InlineData("rtmps://user@ingest.example.com/app")]
    [InlineData("rtmps://user:pass@ingest.example.com")]
    [InlineData("RTMPS://USER:PASS@INGEST.EXAMPLE.COM/app")]
    [InlineData("rtmps://ingest.example.com@evil.example/app")]
    [InlineData("rtmps://ingest.example.com:443@evil.example/app")]
    [InlineData("rtmps://ingest.example.com#@evil.example/app")]
    public void A_secure_server_with_a_user_name_or_password_isnt_used_and_says_why(string server)
    {
        // FFmpeg would sign in with them, and its sign-in can connect a second time without checking the certificate
        // against the trusted list.
        var result = DestinationUrl.Build(server, "synthetic-key");

        Assert.False(result.Success);
        Assert.Null(result.Target);
        Assert.Equal(DestinationUrl.NameAndPasswordWarning, result.Error);
        var expected = new ServerSecurity(false, DestinationUrl.NameAndPasswordWarning, null);
        Assert.Equal(expected, DestinationUrl.CheckSecurity(server, DestinationKind.Custom));
        Assert.Equal(expected, DestinationUrl.CheckSecurity(server, DestinationKind.Twitch, runningIsSecure: true));
        Assert.Equal(expected, DestinationUrl.CheckSecurity(server, DestinationKind.Kick, runningIsSecure: false));
        Assert.Equal(expected, DestinationUrl.CheckSecurity(server, DestinationKind.TikTok, runningIsSecure: null));
    }

    [Fact]
    public void A_secure_server_with_a_backslash_before_an_at_sign_is_never_used_or_shown_as_secure()
    {
        // .NET doesn't read it as FFmpeg does, and FFmpeg would find a user name before the "@".
        const string server = @"rtmps://evil.example\@ingest.example.com/app";

        var result = DestinationUrl.Build(server, "synthetic-key");

        Assert.False(result.Success);
        Assert.Null(result.Target);
        Assert.False(DestinationUrl.CheckSecurity(server, DestinationKind.Custom).IsSecure);
        Assert.True(DestinationUrl.HasNameOrPassword(server));
    }

    [Theory]
    [InlineData("rtmps://ingest.example.com/app@x", "synthetic-key", "rtmps://ingest.example.com/app@x/synthetic-key")]
    [InlineData("rtmps://ingest.example.com/app", "synthetic@key", "rtmps://ingest.example.com/app/synthetic@key")]
    [InlineData("rtmp://user:pass@ingest.example.com/app", "synthetic-key", "rtmp://user:pass@ingest.example.com/app/synthetic-key")]
    public void An_at_sign_after_the_server_name_or_in_a_server_that_isnt_secure_works_as_before(string server, string key, string expected)
    {
        var result = DestinationUrl.Build(server, key);

        Assert.True(result.Success, result.Error);
        Assert.Equal(expected, result.Target);
        Assert.NotEqual(DestinationUrl.NameAndPasswordWarning, DestinationUrl.CheckSecurity(server, DestinationKind.Custom).Warning);
    }

    [Theory]
    [InlineData("rtmps://user@ingest.example.com/app", true)]
    [InlineData("rtmps://user:pass@ingest.example.com", true)]
    [InlineData("rtmps://ingest.example.com#@evil.example/app", true)]
    [InlineData(@"rtmps://evil.example\@ingest.example.com/app", true)]
    [InlineData("rtmps:user@ingest.example.com", true)]
    [InlineData("rtmps:/user@ingest.example.com/app", true)]
    [InlineData("rtmps://ingest.example.com/app@x", false)]
    [InlineData("rtmps://ingest.example.com/app/synthetic@key", false)]
    [InlineData("rtmps://ingest.example.com?x=a@b", false)]
    [InlineData("rtmps://ingest.example.com", false)]
    [InlineData("ingest.example.com@evil.example", false)]
    [InlineData("", false)]
    public void A_user_name_or_password_is_found_where_FFmpeg_looks_for_one(string url, bool expected)
    {
        // Like FFmpeg, it looks after "scheme:" (and up to two slashes) and before the first "/" or "?"; to be safe, a "#"
        // doesn't end it. Text without a scheme is a file name to FFmpeg.
        Assert.Equal(expected, DestinationUrl.HasNameOrPassword(url));
    }

    [Fact]
    public void While_live_without_a_secure_connection_a_saved_secure_server_isnt_shown_as_secure_until_its_applied()
    {
        // She switches to the secure server while live: the stream keeps its old connection until Apply now.
        Assert.Equal(new ServerSecurity(false, DestinationUrl.StillNotSecureWarning, null), DestinationUrl.CheckSecurity(DestinationSettings.TwitchDefaultServer, DestinationKind.Twitch, runningIsSecure: false));
        Assert.Equal(new ServerSecurity(false, DestinationUrl.StillNotSecureWarning, null), DestinationUrl.CheckSecurity("rtmps://my.server.example:4443/live", DestinationKind.Custom, runningIsSecure: false));

        // After Apply now (or when it was secure all along), and when nothing runs, it shows as the saved server is.
        Assert.Equal(new ServerSecurity(true, null, null), DestinationUrl.CheckSecurity(DestinationSettings.TwitchDefaultServer, DestinationKind.Twitch, runningIsSecure: true));
        Assert.Equal(new ServerSecurity(true, null, null), DestinationUrl.CheckSecurity(DestinationSettings.TwitchDefaultServer, DestinationKind.Twitch, runningIsSecure: null));
    }

    [Theory]
    [InlineData("rtmp://live.twitch.tv/app", DestinationKind.Twitch, false)]
    [InlineData("rtmp://live.twitch.tv/app", DestinationKind.Twitch, true)]
    [InlineData("rtmp://push.example.com/live", DestinationKind.TikTok, false)]
    [InlineData("rtmp://ingest.example.com/live", DestinationKind.Custom, false)]
    [InlineData("", DestinationKind.YouTube, false)]
    public void While_live_a_saved_server_that_isnt_secure_reads_as_it_always_does(string server, DestinationKind kind, bool runningIsSecure)
    {
        Assert.Equal(DestinationUrl.CheckSecurity(server, kind), DestinationUrl.CheckSecurity(server, kind, runningIsSecure));
    }

    [Theory]
    [InlineData(DestinationMode.Copy)]
    [InlineData(DestinationMode.Vertical)]
    [InlineData(DestinationMode.VerticalFit)]
    public void Secure_targets_check_the_certificate_against_the_trusted_list(DestinationMode mode)
    {
        var dest = new DestinationSettings { Id = "custom1", DisplayName = "My server", Kind = DestinationKind.Custom, Mode = mode };
        const string target = "rtmps://ingest.example.live-video.net/app/synthetic-key";

        var plan = FfmpegArgs.Build(Reader, dest, target, new RelaySettings(), "libx264", trustedRootsFile: RootsFile);

        Assert.Equal(["-tls_verify", "1", "-ca_file", RootsFile, "-flvflags", "no_duration_filesize", "-f", "flv", target], plan.Arguments.TakeLast(9));
        Assert.Single(plan.Arguments, a => a == "-tls_verify");
        var args = plan.Arguments.ToList();
        Assert.True(args.IndexOf("-tls_verify") > args.IndexOf("-i"), "The options belong to the platform's address, never to the relay's own input.");
        Assert.Equal(Reader, args[args.IndexOf("-i") + 1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_a_trusted_list_the_plan_still_checks_certificates(string? rootsFile)
    {
        // The relay makes its plans this way and adds the list right before each start; without one it doesn't start FFmpeg.
        var dest = new DestinationSettings { Id = "twitch", DisplayName = "Twitch", Kind = DestinationKind.Twitch, Mode = DestinationMode.Copy };
        const string target = "rtmps://ingest.global-contribute.live-video.net/app/synthetic-key";

        var plan = FfmpegArgs.Build(Reader, dest, target, new RelaySettings(), "libx264", trustedRootsFile: rootsFile);

        Assert.Equal(["-tls_verify", "1", "-flvflags", "no_duration_filesize", "-f", "flv", target], plan.Arguments.TakeLast(7));
        Assert.DoesNotContain("-ca_file", plan.Arguments);
    }

    [Theory]
    [InlineData(DestinationMode.Copy)]
    [InlineData(DestinationMode.Vertical)]
    public void The_trusted_list_goes_right_after_the_certificate_check_in_place_of_any_earlier_one(DestinationMode mode)
    {
        var dest = new DestinationSettings { Id = "custom1", DisplayName = "My server", Kind = DestinationKind.Custom, Mode = mode };
        const string target = "rtmps://ingest.example.com/app/synthetic-key";
        var plan = FfmpegArgs.Build(Reader, dest, target, new RelaySettings(), "libx264");

        var first = FfmpegArgs.WithTrustedRoots(plan.Arguments, RootsFile);
        var second = FfmpegArgs.WithTrustedRoots(first, "trusted-roots.pem");

        Assert.Equal(["-tls_verify", "1", "-ca_file", RootsFile, "-flvflags", "no_duration_filesize", "-f", "flv", target], first.TakeLast(9));
        Assert.Equal(["-tls_verify", "1", "-ca_file", "trusted-roots.pem", "-flvflags", "no_duration_filesize", "-f", "flv", target], second.TakeLast(9));
        Assert.Single(second, a => a == "-ca_file");
        Assert.Equal(plan.Arguments.Count + 2, second.Count);
        Assert.Equal(plan.Arguments.SkipLast(7), second.SkipLast(9));
        Assert.DoesNotContain("-ca_file", plan.Arguments);
    }

    [Fact]
    public void A_plain_target_never_gets_a_trusted_list()
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.Vertical };
        var plan = FfmpegArgs.Build(Reader, dest, "rtmp://push-rtmp.tiktok.example/game/synthetic-key", new RelaySettings(), "libx264");

        Assert.Throws<ArgumentException>(() => FfmpegArgs.WithTrustedRoots(plan.Arguments, RootsFile));
        Assert.Throws<ArgumentException>(() => FfmpegArgs.WithTrustedRoots(plan.Arguments, " "));
    }

    [Theory]
    [InlineData(@"C:\Users\Alex\AppData\Local\StreamStudioData\runtime\trusted-roots.pem", @"C:\Users\Alex\AppData\Local\StreamStudioData\runtime", @"C:\Users\Alex\AppData\Local\StreamStudioData\runtime\trusted-roots.pem")]
    [InlineData(@"C:\Users\José\AppData\Local\StreamStudioData\runtime\trusted-roots.pem", @"C:\Users\José\AppData\Local\StreamStudioData\runtime", "trusted-roots.pem")]
    [InlineData(@"C:\Users\José\AppData\Local\StreamStudioData\runtime\trusted-roots.pem", @"c:\users\josé\appdata\local\streamstudiodata\runtime\", "trusted-roots.pem")]
    [InlineData(@"C:\Users\José\AppData\Local\StreamStudioData\runtime\trusted-roots.pem", @"C:\Users\José\AppData\Local\StreamStudioData", null)]
    [InlineData(@"C:\Users\José\AppData\Local\StreamStudioData\runtime\trusted-roots.pem", @"C:\StreamStudio\runtime", null)]
    [InlineData(@"C:\StreamStudio\runtime\raíces.pem", @"C:\StreamStudio\runtime", null)]
    [InlineData(null, @"C:\StreamStudio\runtime", null)]
    [InlineData("", @"C:\StreamStudio\runtime", null)]
    [InlineData("  ", @"C:\StreamStudio\runtime", null)]
    public void FFmpeg_gets_the_trusted_list_in_a_form_it_can_open_or_none(string? path, string workingDirectory, string? expected)
    {
        // FFmpeg's secure-connection library opens the list with Windows' older file functions, which may not open other
        // characters: then it's given only the name, as it runs in the list's folder. Otherwise it isn't started.
        Assert.Equal(expected, FfmpegArgs.TrustedRootsArgument(path, workingDirectory));
    }

    [Theory]
    [InlineData("rtmp://push-rtmp.tiktok.example/game/synthetic-key")]
    [InlineData("rtmp://127.0.0.1:19601/live/synthetic-key")]
    public void Plain_targets_get_no_certificate_options(string target)
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.Vertical };

        var plan = FfmpegArgs.Build(Reader, dest, target, new RelaySettings(), "libx264", trustedRootsFile: RootsFile);
        var copy = FfmpegArgs.BuildVerticalCopy(Reader, dest, target, 6000, RootsFile);

        foreach (var args in new[] { plan.Arguments, copy.Arguments })
        {
            Assert.DoesNotContain("-tls_verify", args);
            Assert.DoesNotContain("-ca_file", args);
            Assert.DoesNotContain(RootsFile, args);
            Assert.Equal(["-flvflags", "no_duration_filesize", "-f", "flv", target], args.TakeLast(5));
        }
    }

    [Fact]
    public void TikToks_own_picture_to_a_secure_target_checks_the_certificate_too()
    {
        var dest = new DestinationSettings { Id = "custom2", DisplayName = "Phone server", Kind = DestinationKind.Custom, Mode = DestinationMode.Vertical };
        const string target = "rtmps://ingest.example.com/live/synthetic-key";

        var plan = FfmpegArgs.BuildVerticalCopy("rtmp://127.0.0.1:19600/vertical?user=relay&pass=reader-synthetic", dest, target, 6000, RootsFile);

        Assert.Equal(["-tls_verify", "1", "-ca_file", RootsFile, "-flvflags", "no_duration_filesize", "-f", "flv", target], plan.Arguments.TakeLast(9));
    }

    [Theory]
    [InlineData("rtmps://ingest.example.com/app/key", true)]
    [InlineData("RTMPS://INGEST.EXAMPLE.COM/app/key", true)]
    [InlineData("rtmp://ingest.example.com/app/key", false)]
    [InlineData("rtmp://127.0.0.1:19600/live", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_rtmps_targets_count_as_secure(string? url, bool expected)
    {
        Assert.Equal(expected, FfmpegArgs.IsSecureTarget(url));
    }

    [Fact]
    public void Masked_FFmpeg_arguments_hide_the_key_but_keep_the_certificate_options()
    {
        const string key = "live_000000_syntheticKeyValue";
        var masker = new SecretMasker();
        masker.Register(key);
        var dest = new DestinationSettings { Id = "twitch", DisplayName = "Twitch", Kind = DestinationKind.Twitch, Mode = DestinationMode.Copy };

        var plan = FfmpegArgs.Build(Reader, dest, DestinationSettings.TwitchDefaultServer + "/" + key, new RelaySettings(), "libx264", trustedRootsFile: RootsFile);
        var masked = masker.Mask(string.Join(' ', plan.Arguments));

        Assert.DoesNotContain(key, masked, StringComparison.Ordinal);
        Assert.Contains("-tls_verify 1 -ca_file " + RootsFile, masked, StringComparison.Ordinal);
        Assert.DoesNotContain("reader-synthetic", masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[tls @ 000001a2b3c4d5e6] Peer certificate failed verification", 2)]
    [InlineData("Unable to verify peer certificate: The certificate is NOT trusted.", 2)]
    [InlineData("[tls @ 000001a2b3c4d5e6] The certificate's owner does not match hostname 'ingest.example.com'", 45)]
    public void A_refused_certificate_says_the_key_wasnt_sent(string line, int seconds)
    {
        var twitch = Snapshot("Twitch", DestinationKind.Twitch);
        var expected = RelayErrorMapper.SecureConnectionFailed(twitch, clockLooksWrong: false);

        Assert.Equal(expected, RelayErrorMapper.Map(twitch, "Error opening output files: I/O error", TimeSpan.FromSeconds(seconds), [line, "Error opening output files: I/O error"]));
        Assert.Equal(expected, RelayErrorMapper.Map(twitch, line, TimeSpan.FromSeconds(seconds)));
        Assert.Contains("your stream key wasn't sent", expected, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[tls @ 000001a2b3c4d5e6] Error in the pull function.")]
    [InlineData("[tls @ 000001a2b3c4d5e6] A TLS fatal alert has been received.")]
    [InlineData("A TLS packet with unexpected length was received.")]
    public void Other_secure_connection_trouble_right_away_says_what_to_try(string line)
    {
        var youtube = Snapshot("YouTube", DestinationKind.YouTube);
        var recent = new[] { line, "Error opening output files: I/O error" };

        Assert.Equal(RelayErrorMapper.SecureConnectionTrouble(youtube), RelayErrorMapper.Map(youtube, "Error opening output files: I/O error", TimeSpan.FromSeconds(3), recent));
        // After a while live, it's a dropped stream like any other.
        Assert.Equal("YouTube stopped streaming. Stream Studio will try again.", RelayErrorMapper.Map(youtube, "Error opening output files: I/O error", TimeSpan.FromSeconds(40), recent));
    }

    [Fact]
    public void A_server_that_cant_be_reached_isnt_a_secure_connection_problem()
    {
        var twitch = Snapshot("Twitch", DestinationKind.Twitch);

        Assert.Equal(
            "Couldn't reach Twitch's server — check your internet connection and the server address.",
            RelayErrorMapper.Map(twitch, "[rtmps @ 000001a2b3c4d5e6] Cannot open connection tls://ingest.global-contribute.live-video.net:443", TimeSpan.FromSeconds(2)));
        // FFmpeg's very last line is often only "I/O error": then it reads like any refused stream, as for a plain server.
        Assert.Equal(
            "Twitch closed the connection — the stream key may be wrong or expired.",
            RelayErrorMapper.Map(twitch, "Error opening output files: I/O error", TimeSpan.FromSeconds(2), ["[rtmps @ 000001a2b3c4d5e6] Cannot open connection tls://ingest.global-contribute.live-video.net:443", "Error opening output files: I/O error"]));
    }

    [Fact]
    public void The_certificate_line_is_kept_for_copy_details()
    {
        string[] lines = ["[tls @ 0001] Peer certificate failed verification", "[tls @ 0002] The certificate's owner does not match hostname", "Error opening output files: I/O error"];

        Assert.Equal("[tls @ 0002] The certificate's owner does not match hostname", RelayErrorMapper.FindSecureProblem(lines));
        Assert.Null(RelayErrorMapper.FindSecureProblem(["Connection refused", "Error opening output files: I/O error"]));
        Assert.Null(RelayErrorMapper.FindSecureProblem([]));
    }

    [Fact]
    public void Secure_connection_messages_use_plain_words()
    {
        var kick = Snapshot("Kick", DestinationKind.Kick);

        Assert.Equal(
            "Couldn't make a secure connection to Kick, so your stream key wasn't sent. Your PC's date or time may be wrong: check them in Windows Settings → Time & language. Stream Studio keeps trying.",
            RelayErrorMapper.SecureConnectionFailed(kick, clockLooksWrong: true));
        Assert.Equal(
            "Couldn't make a secure connection to Kick, so your stream key wasn't sent. Check that your PC's date and time are right, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.",
            RelayErrorMapper.SecureConnectionFailed(kick, clockLooksWrong: false));
        Assert.Equal(
            "Couldn't make a secure connection to Kick. Check Kick's server address under Advanced on Go Live, or try another network: some public Wi-Fi (in hotels or cafés, for example) blocks secure connections. Stream Studio keeps trying.",
            RelayErrorMapper.SecureConnectionTrouble(kick));
        Assert.Equal(
            "Couldn't make a secure connection to Kick, so your stream key wasn't sent. Stream Studio keeps trying. If this doesn't clear up in a minute, close Stream Studio and open it again.",
            RelayErrorMapper.TrustedListUnavailable(kick));
        foreach (var message in new[] { RelayErrorMapper.SecureConnectionFailed(kick, true), RelayErrorMapper.SecureConnectionFailed(kick, false), RelayErrorMapper.SecureConnectionTrouble(kick), RelayErrorMapper.TrustedListUnavailable(kick) })
        {
            Assert.DoesNotContain("TLS", message, StringComparison.Ordinal);
            Assert.DoesNotContain("RTMP", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("certificate", message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static DestinationSettingsSnapshot Snapshot(string name, DestinationKind kind) =>
        new(name.ToLowerInvariant(), kind, name, true, "rtmps://ingest.example.com/app", DestinationMode.Copy, "synthetic-key", "fingerprint");
}
