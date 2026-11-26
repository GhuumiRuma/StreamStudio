using StreamStudio.Core.Obs.Requests;

namespace StreamStudio.Core.Tests.Obs;

public class ObsRequestTests
{
    [Fact]
    public void A_field_left_null_isnt_sent_and_a_request_without_fields_sends_nothing()
    {
        Assert.Equal("""{"sceneName":"Main","sceneItemId":7}""", new SetSceneItemExtras("Main", 7, null, null).RequestData()!.ToJsonString());
        Assert.Null(new GetSceneList().RequestData());
    }

    [Fact]
    public void Stream_settings_are_sent_even_when_a_restored_backup_holds_null()
    {
        Assert.Equal("""{"streamServiceType":"rtmp_custom","streamServiceSettings":null}""", new SetStreamServiceSettings("rtmp_custom", null).RequestData()!.ToJsonString());
    }
}
