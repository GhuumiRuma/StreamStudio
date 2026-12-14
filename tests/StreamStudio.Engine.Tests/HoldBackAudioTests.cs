using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>How late the sound goes while the makeup holds cameras back.</summary>
public sealed class HoldBackAudioTests
{
    [Fact]
    public void Each_camera_waits_only_as_long_as_its_own_picture_and_microphones_as_long_as_the_longest()
    {
        const long slow = 66_666_667;
        const long fast = 16_666_667;

        var (microphones, cameras) = HoldBackAudio.Delays([("slow", slow), ("fast", fast), ("fast", fast / 2)]);

        Assert.Equal(slow, microphones);
        Assert.Equal(slow, cameras["slow"]);
        Assert.Equal(fast, cameras["fast"]);
        Assert.Equal(2, cameras.Count);
    }

    [Fact]
    public void Nothing_held_means_nothing_waits()
    {
        var (microphones, cameras) = HoldBackAudio.Delays([]);

        Assert.Equal(0, microphones);
        Assert.Empty(cameras);
    }
}
