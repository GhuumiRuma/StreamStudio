using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class CameraFieldTests
{
    private static readonly ObsDShowSettings Start = ObsDShowSettings.Defaults(captureCard: false);

    [Fact]
    public void Each_field_changes_only_its_own_setting_from_what_the_form_sent()
    {
        Assert.Equal(Start with { UseCustomAudioDevice = true }, Apply(CameraField.OtherSound, true));
        Assert.Equal(Start with { AudioDeviceId = "mic-2" }, Apply(CameraField.SoundDevice, "mic-2"));
        Assert.Equal(Start with { FrameInterval = 333333 }, Apply(CameraField.FrameRate, "333333"));
        Assert.Equal(Start with { VideoFormat = 2 }, Apply(CameraField.VideoFormat, "2"));
        Assert.Equal(Start with { Buffering = ObsDShowSettings.BufferingOff }, Apply(CameraField.Buffering, "2"));
        Assert.Equal(Start with { KeepRunningWhenHidden = true }, Apply(CameraField.KeepRunning, true));
        Assert.Equal(Start with { FlipVertically = true }, Apply(CameraField.Flip, true));
        Assert.Equal(Start with { ColorSpace = "709" }, Apply(CameraField.ColorSpace, "709"));
        Assert.Equal(Start with { ColorRange = "full" }, Apply(CameraField.ColorRange, "full"));
    }

    [Fact]
    public void Nothing_sent_means_none_and_the_default_colours()
    {
        var custom = Start with { AudioDeviceId = "mic-2", ColorSpace = "709", ColorRange = "full", FlipVertically = true };

        Assert.Equal("", CameraField.SoundDevice.Change(null)!(custom).AudioDeviceId);
        Assert.Equal("default", CameraField.ColorSpace.Change(null)!(custom).ColorSpace);
        Assert.Equal("default", CameraField.ColorRange.Change(null)!(custom).ColorRange);
        Assert.False(CameraField.Flip.Change(null)!(custom).FlipVertically);
    }

    [Fact]
    public void A_value_a_list_cannot_have_changes_nothing()
    {
        Assert.Null(CameraField.FrameRate.Change("fast"));
        Assert.Null(CameraField.VideoFormat.Change(null));
        Assert.Null(CameraField.Buffering.Change("1.5"));
    }

    private static ObsDShowSettings Apply(CameraField field, object? value) => field.Change(value)!(Start);
}
