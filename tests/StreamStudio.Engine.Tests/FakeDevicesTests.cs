using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Session;

namespace StreamStudio.Engine.Tests;

public sealed class FakeDevicesTests
{
    [Theory]
    [InlineData("1", @"C:\test-root", true)]
    [InlineData("1", null, false)]
    [InlineData("1", "  ", false)]
    [InlineData(null, @"C:\test-root", false)]
    [InlineData("true", @"C:\test-root", false)]
    public void Only_a_test_copy_that_asks_gets_made_up_devices(string? flag, string? dataRoot, bool enabled)
    {
        string? Environment(string name) => name == FakeDevices.Variable ? flag : name == "STREAMSTUDIO_DATA_ROOT" ? dataRoot : null;
        Assert.Equal(enabled, FakeDevices.Enabled(Environment));
    }

    [Fact]
    public void Camera_lists_look_like_win_dshow_lists()
    {
        Assert.Equal([FakeDevices.CaptureCard, FakeDevices.Webcam], Names("video_device_id"));
        Assert.Equal(FakeDevices.CaptureCardId, Values("video_device_id")[0]);
        Assert.Equal(FakeDevices.CaptureCard, CaptureDevices.NameFromDeviceId(FakeDevices.CaptureCardId));
        Assert.True(CaptureDevices.LooksLikeCaptureCard(FakeDevices.CaptureCard));
        Assert.True(CaptureDevices.MayReceiveHdr(FakeDevices.CaptureCard));
        Assert.False(CaptureDevices.LooksLikeCaptureCard(FakeDevices.Webcam));

        Assert.Contains("1920x1080", Values("resolution"));
        Assert.Equal(["-1", "0", "166667", "333333"], Values("frame_interval"));
        Assert.Equal(["0", "201", "204", "301"], Values("video_format"));
        Assert.NotEmpty(Values("audio_device_id"));
        Assert.All(FakeDevices.Items("dshow_input", "video_device_id")!, item => Assert.True(item!["itemEnabled"]!.GetValue<bool>()));
        Assert.Null(FakeDevices.Items("dshow_input", "deactivate_when_not_showing"));
        Assert.Null(FakeDevices.Items("wasapi_input_capture", "device_id"));
        Assert.Null(FakeDevices.Items("window_capture", "window"));
        Assert.Contains("dshow_input", FakeDevices.Kinds);
    }

    private static string[] Names(string property) =>
        FakeDevices.Items("dshow_input", property)!.Select(i => i!["itemName"]!.GetValue<string>()).ToArray();

    private static string[] Values(string property) =>
        FakeDevices.Items("dshow_input", property)!
            .Select(i => i!["itemValue"] is JsonValue v && v.TryGetValue<long>(out var n) ? n.ToString(CultureInfo.InvariantCulture) : i!["itemValue"]!.GetValue<string>())
            .ToArray();
}
