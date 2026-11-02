using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Obs;

public sealed class EngineWordingTests
{
    [Theory]
    [InlineData("That scene isn't in OBS any more.", "That scene isn't there any more.")]
    [InlineData("OBS isn't connected.", "The video engine isn't running.")]
    [InlineData("OBS isn't connected, so nothing can be added right now.", "The video engine isn't running, so nothing can be added right now.")]
    [InlineData("Your OBS can't add this kind of source.", "Stream Studio can't add this kind of source.")]
    [InlineData("OBS didn't say where it put the source.", "The video engine didn't say where it put the source.")]
    [InlineData("Your version of OBS doesn't have this filter.", "The video engine doesn't have this filter.")]
    [InlineData("Couldn't read your scenes from OBS. Trying again soon.", "Couldn't read your scenes from the video engine. Trying again soon.")]
    [InlineData("Connect to OBS first.", "The video engine is still starting. Try again in a moment.")]
    [InlineData("OBS has no scenes yet.", "There are no scenes yet.")]
    [InlineData("OBS has no sound yet. Add a microphone or your desktop audio with “Add a source” on the Studio page.", "There's no sound yet. Add a microphone or your desktop audio with “Add a source” on the Studio page.")]
    [InlineData("Viewers can't hear this. OBS only plays it in your headphones.", "Viewers can't hear this. It only plays in your headphones.")]
    [InlineData("OBS doesn't see a camera. Plug it in (and close other apps using it), then press Look again.", "Stream Studio doesn't see a camera. Plug it in (and close other apps using it), then press Look again.")]
    [InlineData("Getting the picture from OBS…", "Getting the picture…")]
    [InlineData("Your picture shows here once OBS is connected.", "Your picture shows here once the video engine is running.")]
    [InlineData("Overlay in OBS: connected", "Overlay on stream: connected")]
    [InlineData("Add the overlay in OBS so your stickers, sounds and widgets appear on stream.", "Add the overlay to a scene so your stickers, sounds and widgets appear on stream.")]
    [InlineData("Test messages appear only in the in-app preview, not in OBS.", "Test messages appear only in the in-app preview, not on stream.")]
    [InlineData("Stream Studio sends Twitch your OBS stream unchanged.", "Stream Studio sends Twitch your stream unchanged.")]
    [InlineData("Reading OBS's settings…", "Reading the video engine's settings…")]
    [InlineData("OBS's quality from before Monday", "The video engine's quality from before Monday")]
    [InlineData("Couldn't copy the picture for OBS. Check there's space on your PC and try again.", "Couldn't copy the picture. Check there's space on your PC and try again.")]
    [InlineData("Asking OBS…", "Looking…")]
    [InlineData("Asking OBS what it can add…", "Checking what you can add…")]
    [InlineData("On stream needs the overlay in OBS with “Control audio via OBS”.", "On stream needs the Stream Studio overlay in your scene.")]
    [InlineData("OBS is below 1080p, so vertical video will use the Light size.", "Your stream is below 1080p, so vertical video will use the Light size.")]
    [InlineData("Your PC can't keep up with the vertical video for TikTok. Try the Light preset in Settings, or lower OBS's output resolution.", "Your PC can't keep up with the vertical video for TikTok. Try the Light preset in Settings, or pick a lighter stream quality on the Studio page.")]
    [InlineData("OBS already hears “Mic/Aux” in every scene. Adding the same device again makes it sound doubled, so only add a different one.", "Stream Studio already hears “Mic/Aux” in every scene. Adding the same device again makes it sound doubled, so only add a different one.")]
    [InlineData("“Camera” isn't in OBS any more.", "“Camera” isn't there any more.")]
    [InlineData("OBS shows your stickers, sounds and widgets.", "Your stream shows your stickers, sounds and widgets.")]
    public void Rewrites_stage_one_messages_in_plain_engine_words(string obs, string engine)
    {
        Assert.Equal(engine, EngineWording.ForEngine(obs));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Your stream is live.")]
    [InlineData("obs-browser and OBSERVER stay as they are.")]
    public void Leaves_messages_without_OBS_alone(string? message)
    {
        Assert.Equal(message, EngineWording.ForEngine(message));
    }

    public static TheoryData<Exception> Failures() => new()
    {
        new ObsRequestException("CreateInput", ObsRequestException.ResourceAlreadyExists, null),
        new ObsRequestException("GetInputSettings", ObsRequestException.ResourceNotFound, null),
        new ObsRequestException("GetSourceFilterKindList", ObsRequestException.UnknownRequestType, null),
        new ObsRequestException("StartRecord", ObsRequestException.OutputRunning, null),
        new ObsRequestException("SetInputSettings", ObsRequestException.InvalidResourceState, null),
        new ObsRequestException("CreateSourceFilter", 605, null),
        new ObsRequestException("GetSceneList", 207, null),
        new ObsRequestException("SetInputSettings", 703, "No such device."),
        new TimeoutException("The video engine didn't answer GetSceneList in time."),
        new EngineDisconnectedException("The engine pipe closed."),
        new ObsException("OBS isn't connected."),
        new InvalidOperationException("That scene isn't in OBS any more."),
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Built_in_engine_errors_never_mention_OBS(Exception failure)
    {
        var message = ObsErrors.Describe(failure, builtInEngine: true);

        Assert.DoesNotContain("OBS", message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    [Fact]
    public void Own_OBS_errors_keep_their_wording()
    {
        var failure = new ObsRequestException("CreateInput", ObsRequestException.ResourceAlreadyExists, null);

        Assert.Equal(ObsErrors.Describe(failure), ObsErrors.Describe(failure, builtInEngine: false));
        Assert.Equal("Something already has that name. Pick another one.", ObsErrors.Describe(failure, builtInEngine: true));
    }

    [Fact]
    public void Engine_comments_are_passed_on_as_the_video_engine_speaking()
    {
        var message = ObsErrors.Describe(new ObsRequestException("SetInputSettings", 703, "No such device."), builtInEngine: true);

        Assert.Equal("The video engine said: No such device.", message);
    }
}
