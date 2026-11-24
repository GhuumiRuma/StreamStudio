using StreamStudio.Engine.Contracts.Sources;

namespace StreamStudio.Core.Tests.Security;

public sealed class WebPageSourcesTests
{
    private const string FakeToken = "FAKE0TOKEN0abcdefghijklmnop0123456789";

    [Theory]
    [InlineData("http://127.0.0.1:19811/overlay?token=" + FakeToken, false, 19811, true)]
    [InlineData("http://localhost:19811/overlay/?token=" + FakeToken, false, 19811, true)]
    [InlineData("http://127.0.0.1:19811/OVERLAY", false, 19811, true)]
    [InlineData("http://127.0.0.1:19812/overlay?token=" + FakeToken, false, 19811, false)]
    [InlineData("http://127.0.0.1:19811/overlay?token=" + FakeToken, true, 19811, false)]
    [InlineData("http://127.0.0.1:19811/overlay?token=" + FakeToken, false, 0, false)]
    [InlineData("http://127.0.0.1:19811/overlay/assets/overlay.css", false, 19811, false)]
    [InlineData("http://192.168.1.20:19811/overlay", false, 19811, false)]
    [InlineData("https://example.com:19811/overlay", false, 19811, false)]
    [InlineData("not a web address", false, 19811, false)]
    [InlineData("", false, 19811, false)]
    [InlineData(null, false, 19811, false)]
    public void Knows_Stream_Studios_own_overlay_page_on_this_PC(string? url, bool localFile, int port, bool overlay) =>
        Assert.Equal(overlay, WebPageSources.IsOverlayPage(url, localFile, port));

    [Theory]
    [InlineData("https://streamlabs.com/widgets/chat-box/v1/" + FakeToken, false, true)]
    [InlineData("https://streamlabs.com/chat-box/v1/" + FakeToken, false, true)]
    [InlineData("https://streamlabs.com/widgets/chat-box/v1/" + FakeToken, true, false)]
    [InlineData("https://streamlabs.com/alert-box/v3/" + FakeToken, false, false)]
    [InlineData("http://127.0.0.1:19811/overlay?token=" + FakeToken, false, false)]
    [InlineData(null, false, false)]
    public void Knows_a_chat_box_from_another_site_the_way_bringing_scenes_over_does(string? url, bool localFile, bool chatBox) =>
        Assert.Equal(chatBox, WebPageSources.IsChatBoxPage(url, localFile));
}