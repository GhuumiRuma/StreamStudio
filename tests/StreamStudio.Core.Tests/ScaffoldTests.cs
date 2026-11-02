using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests;

public class ScaffoldTests
{
    [Fact]
    public void VerticalSafeZoneIsTheCentre9By16Strip()
    {
        Assert.Equal(607.5, Stage.VerticalSafeWidth);
        Assert.Equal(656.25, Stage.VerticalSafeLeft);
        Assert.Equal(1263.75, Stage.VerticalSafeRight);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.png", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef.png", false)]
    [InlineData("../secrets.dat", false)]
    [InlineData("0123456789abcdef0123456789abcdef.svg", false)]
    public void MediaIdsAreStrict(string id, bool valid) => Assert.Equal(valid, MediaIds.IsValid(id));

    [Fact]
    public void StudioStateRoundTripsThroughJson()
    {
        var state = StudioState.CreateDefault();
        var clone = StudioJson.DeepClone(state);
        Assert.Equal(3, clone.Screens.Count);
        Assert.NotSame(state.Screens[0], clone.Screens[0]);
        Assert.Contains("\"kind\":\"startingSoon\"", System.Text.Json.JsonSerializer.Serialize(state, StudioJson.Wire));
    }
}
