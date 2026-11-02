using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsQualityTests
{
    /// <summary>Her OBS: Simple mode, NVENC at 2500 kbps, a custom server, 1920 × 1080 scaled to 1280 × 720 at 30 fps.</summary>
    private static ObsQualityInfo Hers(string obsVersion = "29.1.3") =>
        new(new ObsVideoSettings(1920, 1080, 1280, 720, 30, 1), false, "nvenc", "CBR", 2500, 0, false, obsVersion);

    [Theory]
    [InlineData(ObsEncoderFamily.Nvenc, null, "jim_nvenc")]
    [InlineData(ObsEncoderFamily.Nvenc, "29.1.3", "jim_nvenc")]
    [InlineData(ObsEncoderFamily.Nvenc, "30.2.3", "jim_nvenc")]
    [InlineData(ObsEncoderFamily.Nvenc, "31.0.0", "obs_nvenc_h264_tex")]
    [InlineData(ObsEncoderFamily.Nvenc, "32.0.1", "obs_nvenc_h264_tex")]
    [InlineData(ObsEncoderFamily.QuickSync, "29.1.3", "obs_qsv11_v2")]
    [InlineData(ObsEncoderFamily.Amd, "31.1.0", "h264_texture_amf")]
    [InlineData(ObsEncoderFamily.X264, "31.1.0", "obs_x264")]
    [InlineData(ObsEncoderFamily.Unknown, null, "obs_x264")]
    public void PicksTheH264EncoderThisObsVersionHas(ObsEncoderFamily family, string? obsVersion, string expected) =>
        Assert.Equal(expected, ObsQuality.EncoderIdFor(family, ObsCapabilities.ParseVersion(obsVersion)));

    [Theory]
    [InlineData("nvenc", ObsEncoderFamily.Nvenc)]
    [InlineData("jim_nvenc", ObsEncoderFamily.Nvenc)]
    [InlineData("obs_nvenc_h264_tex", ObsEncoderFamily.Nvenc)]
    [InlineData("x264", ObsEncoderFamily.X264)]
    [InlineData("obs_x264", ObsEncoderFamily.X264)]
    [InlineData("qsv", ObsEncoderFamily.QuickSync)]
    [InlineData("obs_qsv11_soft_v2", ObsEncoderFamily.QuickSync)]
    [InlineData("amd", ObsEncoderFamily.Amd)]
    [InlineData("h264_fallback_amf", ObsEncoderFamily.Amd)]
    [InlineData("ffmpeg_svt_av1", ObsEncoderFamily.Other)]
    [InlineData("", ObsEncoderFamily.Unknown)]
    [InlineData(null, ObsEncoderFamily.Unknown)]
    public void KnowsWhichHardwareAnEncoderUses(string? encoderId, ObsEncoderFamily expected) =>
        Assert.Equal(expected, ObsQuality.FamilyOf(encoderId));

    [Theory]
    [InlineData("obs_x264", true, true)]
    [InlineData("jim_nvenc", true, true)]
    [InlineData("obs_nvenc_h264_tex", true, true)]
    [InlineData("obs_nvenc_h264_soft", true, true)]
    [InlineData("obs_qsv11_v2", true, true)]
    [InlineData("obs_qsv11_soft", true, true)]
    [InlineData("obs_qsv11_soft_v2", true, true)]
    [InlineData("h264_texture_amf", true, true)]
    [InlineData("h264_fallback_amf", true, true)]
    [InlineData("jim_hevc_nvenc", true, false)]
    [InlineData("obs_nvenc_hevc_tex", true, false)]
    [InlineData("jim_av1_nvenc", true, false)]
    [InlineData("h265_texture_amf", true, false)]
    [InlineData("nvenc", true, false)]
    [InlineData("nvenc", false, true)]
    [InlineData("x264_lowcpu", false, true)]
    [InlineData("qsv", false, true)]
    [InlineData("amd", false, true)]
    [InlineData("nvenc_hevc", false, false)]
    [InlineData("nvenc_av1", false, false)]
    [InlineData("jim_nvenc", false, false)]
    public void KnowsWhichEncodersMakeH264(string encoderId, bool advancedMode, bool expected) =>
        Assert.Equal(expected, ObsQuality.IsH264(encoderId, advancedMode));

    [Theory]
    [InlineData(1920, 1080, 720, 1280, 720)]
    [InlineData(1920, 1080, 1080, 1920, 1080)]
    [InlineData(2560, 1440, 1080, 1920, 1080)]
    [InlineData(3440, 1440, 1080, 2580, 1080)]
    [InlineData(1366, 768, 720, 1280, 720)]
    [InlineData(1080, 1920, 720, 720, 1280)]
    [InlineData(1280, 720, 1080, 1280, 720)]
    [InlineData(1279, 719, 1080, 1278, 718)]
    [InlineData(0, 1080, 720, 0, 0)]
    public void ScalesThePictureDownKeepingItsShapeWithEvenSizes(int baseWidth, int baseHeight, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), ObsQuality.OutputSize(baseWidth, baseHeight, height));

    [Fact]
    public void ExplainsHerOldSettingsInPlainWords()
    {
        var info = Hers();

        Assert.Equal(250 / 30d, info.EffectiveKeyframeSeconds!.Value, 3);
        Assert.Equal(
            [
                "Picture: 1280 × 720 (720p), 30 frames a second (OBS draws at 1920 × 1080 and scales it down)",
                "Encoder: your NVIDIA graphics card (NVENC)",
                "Bitrate: 2500 kbps, constant (CBR)",
                "Keyframes: automatically, about every 8 seconds",
                "OBS's output mode: Simple",
            ],
            ObsQuality.Describe(info));
        var warning = Assert.Single(ObsQuality.Warnings(info));
        Assert.Contains("keyframe every 2 seconds", warning, StringComparison.Ordinal);
        Assert.Contains("about every 8 seconds", warning, StringComparison.Ordinal);
        Assert.Null(ObsQuality.MatchingPreset(info));
    }

    [Theory]
    [InlineData("29.1.3", "jim_nvenc")]
    [InlineData("31.1.0", "obs_nvenc_h264_tex")]
    public void RecommendedForHerChangesThePictureAndTheEncoderAndSaysWhat(string obsVersion, string encoderId)
    {
        var plan = ObsQuality.Plan(Hers(obsVersion), ObsQualityPreset.Recommended);

        Assert.False(plan.NothingToDo);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), plan.NewVideo);
        Assert.True(plan.EncoderChange);
        Assert.Equal(encoderId, plan.EncoderId);
        Assert.Equal(
            [
                "Picture size: 1280 × 720 → 1920 × 1080",
                "Bitrate: 2500 kbps → 6000 kbps",
                "Keyframes: automatically, about every 8 seconds → every 2 seconds",
                "OBS's output mode: Simple → Advanced (only Advanced can do 2-second keyframes with Stream Studio)",
            ],
            plan.Changes);
    }

    [Fact]
    public void LightKeepsHerPictureAndChangesOnlyTheEncoder()
    {
        var plan = ObsQuality.Plan(Hers(), ObsQualityPreset.Light);

        Assert.Null(plan.NewVideo);
        Assert.True(plan.EncoderChange);
        Assert.Equal("Bitrate: 2500 kbps → 3000 kbps", plan.Changes[0]);
        Assert.DoesNotContain(plan.Changes, c => c.StartsWith("Picture", StringComparison.Ordinal));
    }

    [Fact]
    public void ANtscFrameRateCountsAsAChange()
    {
        var info = Hers() with { Video = new ObsVideoSettings(1920, 1080, 1280, 720, 30000, 1001) };

        var plan = ObsQuality.Plan(info, ObsQualityPreset.Light);

        Assert.Equal(new ObsVideoSettings(1920, 1080, 1280, 720, 30, 1), plan.NewVideo);
        Assert.Contains("Frames a second: 29.97 → 30", plan.Changes);
    }

    [Fact]
    public void AdvancedModeWithTheRightSettingsMatchesAPresetAndNeedsNothing()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, "jim_nvenc", "CBR", 6000, 2, false, "29.1.3");

        Assert.Equal(ObsQualityPreset.Recommended, ObsQuality.MatchingPreset(info));
        Assert.True(ObsQuality.Plan(info, ObsQualityPreset.Recommended).NothingToDo);
        Assert.Empty(ObsQuality.Warnings(info));
        Assert.Equal("every 2 seconds", ObsQuality.KeyframeText(info));
    }

    [Fact]
    public void AdvancedModeKeepsItsH264EncoderAndFixesTheRest()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, "obs_x264", "VBR", 8000, 0, false, "31.1.0");

        var plan = ObsQuality.Plan(info, ObsQualityPreset.Recommended);

        Assert.Equal("obs_x264", plan.EncoderId);
        Assert.Null(plan.NewVideo);
        Assert.Equal(
            [
                "Bitrate: 8000 kbps → 6000 kbps",
                "Bitrate type: constant (CBR), as Twitch wants",
                "Keyframes: automatically, about every 8 seconds → every 2 seconds",
            ],
            plan.Changes);
        Assert.Equal(3, ObsQuality.Warnings(info).Count);
    }

    [Theory]
    [InlineData("jim_hevc_nvenc", "29.1.3", "jim_nvenc", "Encoder: your NVIDIA graphics card (NVENC), making H.264 video (what Twitch needs)")]
    [InlineData("obs_nvenc_av1_tex", "31.1.0", "obs_nvenc_h264_tex", "Encoder: your NVIDIA graphics card (NVENC), making H.264 video (what Twitch needs)")]
    [InlineData("ffmpeg_svt_av1", "31.1.0", "obs_x264", "Encoder: your processor (x264), making H.264 video (what Twitch needs)")]
    public void AnEncoderThatIsntH264SwitchesToH264OnTheSameHardware(string encoderId, string obsVersion, string expectedEncoder, string expectedLine)
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, encoderId, "CBR", 6000, 2, false, obsVersion);

        var plan = ObsQuality.Plan(info, ObsQualityPreset.Recommended);

        Assert.Equal(expectedEncoder, plan.EncoderId);
        Assert.True(plan.EncoderChange);
        Assert.Contains(expectedLine, plan.Changes);
        Assert.Contains(ObsQuality.Warnings(info), w => w.Contains("H.264", StringComparison.Ordinal));
    }

    [Fact]
    public void ABuiltInServiceSetsTheKeyframesInSimpleMode()
    {
        var info = Hers() with { KeyframesFromService = true };

        Assert.Equal(2d, info.EffectiveKeyframeSeconds);
        Assert.Equal("every 2 seconds (set by the streaming service)", ObsQuality.KeyframeText(info));
        Assert.Empty(ObsQuality.Warnings(info));
    }

    [Theory]
    [InlineData(1, 30, "nvenc", "every second")]
    [InlineData(4, 30, "nvenc", "every 4 seconds")]
    [InlineData(0, 60, "nvenc", "automatically, about every 4 seconds")]
    [InlineData(0, 30, "qsv", "automatically")]
    public void DescribesKeyframes(int keyframeSeconds, int fps, string encoderId, string expected)
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, fps, 1), false, encoderId, "CBR", 6000, keyframeSeconds, false, "29.1.3");

        Assert.Equal(expected, ObsQuality.KeyframeText(info));
    }

    [Theory]
    [InlineData("29.1.3", "jim_nvenc", "preset2")]
    [InlineData("31.0.0", "obs_nvenc_h264_tex", "preset")]
    public void SwitchingFromSimpleModeKeepsHerRecordingChoicesAndNvencSpeedPreset(string obsVersion, string encoderId, string presetKey)
    {
        Assert.Equal(encoderId, ObsQuality.Plan(Hers(obsVersion), ObsQualityPreset.Recommended).EncoderId);
        var basic = IniDocument.Parse(
            "[General]\nName=Untitled\n\n[Output]\nMode=Simple\n\n[SimpleOutput]\nFilePath=C:\\Users\\her\\Videos\nRecFormat2=mkv\nStreamEncoder=nvenc\n" +
            "VBitrate=2500\nABitrate=160\nNVENCPreset2=p5\nRecRB=false\n\n[AdvOut]\nRecFilePath=D:\\Old\nRescale=true\nRescaleRes=1280x720\nRescaleFilter=3\n");

        var write = ObsQuality.WriteEncoder(basic, null, ObsQualityPreset.Recommended, encoderId);

        Assert.Equal("Advanced", basic.Get("Output", "Mode"));
        Assert.Equal(encoderId, basic.Get("AdvOut", "Encoder"));
        Assert.Equal("D:\\Old", basic.Get("AdvOut", "RecFilePath"));
        Assert.Equal("mkv", basic.Get("AdvOut", "RecFormat2"));
        Assert.Equal("false", basic.Get("AdvOut", "RecRB"));
        Assert.Equal("160", basic.Get("AdvOut", "Track1Bitrate"));
        Assert.Equal("false", basic.Get("AdvOut", "Rescale"));
        Assert.Equal("0", basic.Get("AdvOut", "RescaleFilter"));
        Assert.Equal("2500", basic.Get("SimpleOutput", "VBitrate"));
        Assert.Equal(7, write.IniChanges.Count);
        Assert.Null(write.OldStreamEncoderText);

        var json = JsonNode.Parse(write.NewStreamEncoderText)!.AsObject();
        Assert.Equal("p5", (string?)json[presetKey]);
        Assert.Null(json[presetKey == "preset" ? "preset2" : "preset"]);
        Assert.Equal("CBR", (string?)json["rate_control"]);
        Assert.Equal(6000, (int?)json["bitrate"]);
        Assert.Equal(2, (int?)json["keyint_sec"]);

        foreach (var change in Enumerable.Reverse(write.IniChanges)) basic.Revert(change);
        Assert.Equal("Simple", basic.Get("Output", "Mode"));
        Assert.Null(basic.Get("AdvOut", "Encoder"));
        Assert.Null(basic.Get("AdvOut", "RecFormat2"));
        Assert.Null(basic.Get("AdvOut", "Track1Bitrate"));
        Assert.Equal("true", basic.Get("AdvOut", "Rescale"));
        Assert.Equal("3", basic.Get("AdvOut", "RescaleFilter"));
        Assert.Equal("D:\\Old", basic.Get("AdvOut", "RecFilePath"));
    }

    [Fact]
    public void SwitchingFromSimpleX264KeepsItsSpeedPreset()
    {
        var basic = IniDocument.Parse("[SimpleOutput]\nStreamEncoder=x264\nPreset=faster\n");

        var write = ObsQuality.WriteEncoder(basic, null, ObsQualityPreset.Light, "obs_x264");

        var json = JsonNode.Parse(write.NewStreamEncoderText)!.AsObject();
        Assert.Equal("faster", (string?)json["preset"]);
        Assert.Equal(3000, (int?)json["bitrate"]);
        Assert.Null(basic.Get("AdvOut", "Rescale"));
        Assert.Null(basic.Get("AdvOut", "RescaleFilter"));
    }

    [Fact]
    public void TheSameAdvancedEncoderKeepsItsOtherSettings()
    {
        var basic = IniDocument.Parse("[Output]\nMode=Advanced\n\n[AdvOut]\nEncoder=jim_nvenc\nRescaleFilter=0\n");
        const string old = "{\"rate_control\":\"VBR\",\"bitrate\":8000,\"preset2\":\"p7\",\"multipass\":\"fullres\",\"bf\":2}";

        var write = ObsQuality.WriteEncoder(basic, old, ObsQualityPreset.Recommended, "jim_nvenc");

        Assert.Empty(write.IniChanges);
        Assert.Equal(old, write.OldStreamEncoderText);
        var json = JsonNode.Parse(write.NewStreamEncoderText)!.AsObject();
        Assert.Equal("p7", (string?)json["preset2"]);
        Assert.Equal("fullres", (string?)json["multipass"]);
        Assert.Equal(2, (int?)json["bf"]);
        Assert.Equal("CBR", (string?)json["rate_control"]);
        Assert.Equal(6000, (int?)json["bitrate"]);
        Assert.Equal(2, (int?)json["keyint_sec"]);
    }

    [Theory]
    [InlineData("{\"rate_control\":\"VBR\",\"bitrate\":8000}", "jim_hevc_nvenc")]
    [InlineData("{not json", "jim_nvenc")]
    public void ADifferentEncoderOrABrokenFileStartsFresh(string old, string oldEncoder)
    {
        var basic = IniDocument.Parse($"[Output]\nMode=Advanced\n\n[AdvOut]\nEncoder={oldEncoder}\n");

        var write = ObsQuality.WriteEncoder(basic, old, ObsQualityPreset.Smooth, "jim_nvenc");

        var json = JsonNode.Parse(write.NewStreamEncoderText)!.AsObject();
        Assert.Equal(["rate_control", "bitrate", "keyint_sec"], json.Select(p => p.Key));
        Assert.Equal(4500, (int?)json["bitrate"]);
        Assert.Equal(oldEncoder == "jim_nvenc" ? 0 : 1, write.IniChanges.Count);
    }

    [Theory]
    [InlineData(null, null, "CBR", 2500, 0, true)]
    [InlineData(null, "jim_nvenc", "CBR", 2500, 0, true)]
    [InlineData(null, "obs_nvenc_h264_tex", "CBR", 10000, 0, true)]
    [InlineData("{}", "obs_nvenc_h264_tex", "CBR", 10000, 0, true)]
    [InlineData("{\"rate_control\":\"VBR\",\"bitrate\":8000,\"keyint_sec\":2}", "jim_nvenc", "VBR", 8000, 2, false)]
    [InlineData("{\"rate_control\":\"cbr\",\"bitrate\":\"4500\",\"keyint_sec\":2.0}", "obs_nvenc_h264_tex", "cbr", 4500, 2, true)]
    [InlineData("{\"bitrate\":6000.4}", "obs_x264", "CBR", 6000, 0, true)]
    public void ReadsStreamEncoderJsonWithEachEncodersDefaults(string? json, string? encoderId, string rate, int bitrate, int keyint, bool cbr)
    {
        var settings = json is null ? null : JsonNode.Parse(json)!.AsObject();

        var (readRate, readBitrate, readKeyint) = ObsQuality.ReadEncoderSettings(settings, encoderId);

        Assert.Equal(rate, readRate);
        Assert.Equal(bitrate, readBitrate);
        Assert.Equal(keyint, readKeyint);
        Assert.Equal(cbr, new ObsQualityInfo(null, true, encoderId, readRate, readBitrate, readKeyint, false, null).IsCbr);
    }

    [Fact]
    public void PresetsStayWithinTwitchsLimitAndHaveShortNames()
    {
        Assert.Equal(["recommended", "sharp-smooth", "smooth", "light"], ObsQualityPreset.All.Select(p => p.Id));
        Assert.Equal("1080p · 30 fps · 6000 kbps", ObsQualityPreset.Recommended.Short);
        Assert.Equal("1080p · 60 fps · 6000 kbps", ObsQualityPreset.SharpSmooth.Short);
        Assert.Equal("720p · 60 fps · 4500 kbps", ObsQualityPreset.Smooth.Short);
        Assert.Same(ObsQualityPreset.Smooth, ObsQualityPreset.Find("smooth"));
        Assert.Same(ObsQualityPreset.SharpSmooth, ObsQualityPreset.Find("sharp-smooth"));
        Assert.Null(ObsQualityPreset.Find("nope"));
        Assert.All(ObsQualityPreset.All, p => Assert.True(p.BitrateKbps <= ObsQuality.TwitchMaxBitrateKbps));
    }

    [Fact]
    public void SharpAndSmoothIsTheBestTwitchTakesWithoutEnhancedBroadcasting()
    {
        var preset = ObsQualityPreset.SharpSmooth;

        Assert.Equal(("Sharp and smooth", 1080, 60, 6000), (preset.Title, preset.Height, preset.Fps, preset.BitrateKbps));
        Assert.Equal("1080p, 60 frames a second, 6000 kbps. Sharp and smooth for games. Best with a graphics card.", preset.Description);
        Assert.All(ObsQualityPreset.All, p => Assert.True(p.Height <= 1080 && p.Fps <= 60, p.Id));
        Assert.Equal([ObsQualityPreset.SharpSmooth], ObsQualityPreset.All.Where(p => ObsQuality.IsHeavy(p.Height * 16 / 9, p.Height, p.Fps)));
        Assert.All(ObsQualityPreset.All, p => Assert.DoesNotContain("OBS", p.Title + p.Description, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("29.1.3", "jim_nvenc")]
    [InlineData("31.1.0", "obs_nvenc_h264_tex")]
    public void SharpAndSmoothForHerIs1080pAt60OnHerGraphicsCard(string obsVersion, string encoderId)
    {
        var plan = ObsQuality.Plan(Hers(obsVersion), ObsQualityPreset.SharpSmooth);

        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), plan.NewVideo);
        Assert.True(plan.EncoderChange);
        Assert.Equal(encoderId, plan.EncoderId);
        Assert.Equal(
            [
                "Picture size: 1280 × 720 → 1920 × 1080",
                "Frames a second: 30 → 60",
                "Bitrate: 2500 kbps → 6000 kbps",
                "Keyframes: automatically, about every 8 seconds → every 2 seconds",
                "OBS's output mode: Simple → Advanced (only Advanced can do 2-second keyframes with Stream Studio)",
            ],
            plan.Changes);
    }

    [Fact]
    public void SharpAndSmoothMatchesOnlyItselfAndOnAGraphicsCardHasNothingToWarnAbout()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(2560, 1440, 1920, 1080, 60, 1), true, "obs_nvenc_h264_tex", "CBR", 6000, 2, false, "32.2.2");

        Assert.Same(ObsQualityPreset.SharpSmooth, ObsQuality.MatchingPreset(info));
        Assert.True(ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth).NothingToDo);
        Assert.Equal(["Frames a second: 60 → 30"], ObsQuality.Plan(info, ObsQualityPreset.Recommended).Changes);
        Assert.Empty(ObsQuality.Warnings(info));
        Assert.Contains("Picture: 1920 × 1080 (1080p), 60 frames a second (Stream Studio draws at 2560 × 1440 and scales it down)", ObsQuality.Describe(info, builtInEngine: true));
    }

    [Fact]
    public void SharpAndSmoothNeverMakesThePictureBiggerThanTheCanvas()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1280, 720, 1280, 720, 30, 1), true, "obs_nvenc_h264_tex", "CBR", 3000, 2, false, "32.2.2");

        var plan = ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth);

        Assert.Equal(new ObsVideoSettings(1280, 720, 1280, 720, 60, 1), plan.NewVideo);
        Assert.DoesNotContain(plan.Changes, c => c.StartsWith("Picture size", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1920, 1080, 30d, false)]
    [InlineData(1280, 720, 60d, false)]
    [InlineData(1280, 720, 30d, false)]
    [InlineData(1920, 1080, 60d, true)]
    [InlineData(1920, 1080, 59.94, true)]
    [InlineData(1920, 1080, 50d, true)]
    [InlineData(2560, 1440, 30d, true)]
    [InlineData(1600, 900, 60d, true)]
    public void KnowsWhichPicturesAreHeavierThan1080pAt30(int width, int height, double fps, bool heavy) =>
        Assert.Equal(heavy, ObsQuality.IsHeavy(width, height, fps));

    [Theory]
    [InlineData("obs_x264", 1920, 1080, 60d, "1080p at 60 frames a second")]
    [InlineData("obs_x264", 1920, 1080, 59.94, "1080p at 59.94 frames a second")]
    [InlineData("obs_x264", 2560, 1440, 30d, "1440p at 30 frames a second")]
    [InlineData("obs_x264", 1600, 900, 60d, "1600 × 900 at 60 frames a second")]
    [InlineData("obs_x264", 1920, 1080, 30d, null)]
    [InlineData("obs_x264", 1280, 720, 60d, null)]
    [InlineData("obs_nvenc_h264_tex", 1920, 1080, 60d, null)]
    [InlineData("h264_texture_amf", 2560, 1440, 60d, null)]
    [InlineData("obs_qsv11_v2", 1920, 1080, 60d, null)]
    public void WarnsPlainlyWhenTheProcessorMakesAHeavyPicture(string encoderId, int width, int height, double fps, string? picture)
    {
        var video = new ObsVideoSettings(width, height, width, height, (int)Math.Round(fps * 1000), 1000);
        var info = new ObsQualityInfo(video, true, encoderId, "CBR", 6000, 2, false, "32.2.2");

        var warnings = ObsQuality.Warnings(info);

        if (picture is null)
        {
            Assert.Empty(warnings);
            return;
        }

        var warning = Assert.Single(warnings);
        Assert.Equal(
            $"Your processor (x264) makes the video, and {picture} is a lot of work for it. While you play, your PC may not keep up and the stream can stutter. If it does, pick Recommended or Smooth motion.",
            warning);
        Assert.DoesNotContain("OBS", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void WarnsAboutTheProcessorInSimpleModeToo()
    {
        var info = Hers() with { EncoderId = "x264", Video = new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), KeyframesFromService = true };

        Assert.StartsWith("Your processor (x264) makes the video, and 1080p at 60 frames a second", Assert.Single(ObsQuality.Warnings(info)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nvenc", false, ObsPresetFit.BestFit)]
    [InlineData("qsv", false, ObsPresetFit.BestFit)]
    [InlineData("amd", false, ObsPresetFit.BestFit)]
    [InlineData("x264", false, ObsPresetFit.MayNotKeepUp)]
    [InlineData("x264_lowcpu", false, ObsPresetFit.MayNotKeepUp)]
    [InlineData("obs_nvenc_h264_tex", true, ObsPresetFit.BestFit)]
    [InlineData("jim_hevc_nvenc", true, ObsPresetFit.BestFit)]
    [InlineData("h264_texture_amf", true, ObsPresetFit.BestFit)]
    [InlineData("obs_x264", true, ObsPresetFit.MayNotKeepUp)]
    [InlineData("ffmpeg_svt_av1", true, ObsPresetFit.MayNotKeepUp)]
    public void SharpAndSmoothIsTheBestFitOnAGraphicsCardAndACautionOnTheProcessor(string encoderId, bool advanced, ObsPresetFit expected)
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), advanced, encoderId, "CBR", 6000, 2, false, "32.2.2");

        Assert.Equal(expected, ObsQuality.Fit(info, ObsQualityPreset.SharpSmooth));
        Assert.Equal(ObsPresetFit.None, ObsQuality.Fit(info, ObsQualityPreset.Recommended));
        Assert.Equal(ObsPresetFit.None, ObsQuality.Fit(info, ObsQualityPreset.Smooth));
        Assert.Equal(ObsPresetFit.None, ObsQuality.Fit(info, ObsQualityPreset.Light));
        Assert.Equal(expected == ObsPresetFit.MayNotKeepUp, ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth).Caution is not null);
        Assert.All(new[] { ObsQualityPreset.Recommended, ObsQualityPreset.Smooth, ObsQualityPreset.Light }, p => Assert.Null(ObsQuality.Plan(info, p).Caution));
    }

    [Theory]
    [InlineData(2560, 1440, "1080p at 60 frames a second")]
    [InlineData(1920, 1080, "1080p at 60 frames a second")]
    [InlineData(1920, 1200, "1080p at 60 frames a second")]
    [InlineData(1280, 720, null)]
    public void TheProcessorCautionDescribesThePictureSharpAndSmoothReallySends(int canvasWidth, int canvasHeight, string? picture)
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(canvasWidth, canvasHeight, 1280, 720, 30, 1), true, "obs_x264", "CBR", 3000, 2, false, "32.2.2");

        var plan = ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth);

        Assert.Equal(picture is null ? null : ObsQuality.ProcessorCaution(picture), plan.Caution);
        Assert.Equal(picture is null ? ObsPresetFit.None : ObsPresetFit.MayNotKeepUp, ObsQuality.Fit(info, ObsQualityPreset.SharpSmooth));
    }
}
