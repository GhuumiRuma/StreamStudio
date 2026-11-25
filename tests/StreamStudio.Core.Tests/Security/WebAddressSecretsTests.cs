using System.Text.Json.Nodes;
using StreamStudio.Core.Tests.Engine.Import;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Tests.Security;

public sealed class WebAddressSecretsTests
{
    private const string FakeToken = "FAKE0TOKEN0abcdefghijklmnop0123456789";

    [Theory]
    [InlineData("https://streamlabs.com/alert-box/v3/FAKE0TOKEN0abcdefghijklmnop0123456789", true, "Streamlabs alert box")]
    [InlineData("https://streamlabs.com/widgets/chat-box/v1/FAKE0TOKEN0abcdefghijklmnop0123456789", true, "Streamlabs chat box")]
    [InlineData("https://streamelements.com/overlay/FAKE0TOKEN0abcdefghijklmnop0123456789", true, "StreamElements overlay")]
    [InlineData("https://example.com/page?api_key=FAKE0TOKEN0abcdefghijklmnop0123456789", true, "Private web page")]
    [InlineData("https://example.com/FAKE0TOKEN0abcdefghijklmnop0123456789", true, "Private web page")]
    [InlineData("http://127.0.0.1:19620/widgets/chat-box/v1/FAKE0TOKEN0abcdefghijklmnop0123456789", false, "Private web page")]
    [InlineData("http://localhost:19620/overlay?token=FAKE0TOKEN0abcdefghijklmnop0123456789", false, "Private web page")]
    public void ClassifiesPrivateWebAddresses(string url, bool isPrivate, string label)
    {
        Assert.Equal(isPrivate, WebAddressSecrets.IsPrivateUrl(url));
        Assert.Equal(label, WebAddressSecrets.LabelForUrl(url));
    }

    public static TheoryData<string, string> EveryStreamlabsWidget()
    {
        var data = new TheoryData<string, string>();
        foreach (var (_, url, label) in StreamlabsWidgetFixtures.All)
        {
            data.Add(url, label);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryStreamlabsWidget))]
    public void EveryStreamlabsWidgetIsPrivateAndShownByItsFriendlyName(string url, string label)
    {
        Assert.True(WebAddressSecrets.IsPrivateUrl(url));
        Assert.Equal(label, WebAddressSecrets.LabelForUrl(url));
    }

    [Fact]
    public void ATokenThatSpellsAWidgetWordDoesNotChangeTheName()
    {
        Assert.Equal("Streamlabs tip jar", WebAddressSecrets.LabelForUrl("https://streamlabs.com/widgets/tip-jar/v1/goal0poll0wheel0media0abcdef0123456789"));
        Assert.Equal("Streamlabs alert box", WebAddressSecrets.LabelForUrl("https://streamlabs.com/alert-box/v3/chat-box0goal0abcdef0123456789"));
    }

    [Theory]
    [InlineData("https://streamlabs.com/widgets/chat-box/v1/" + FakeToken, true)]
    [InlineData("https://STREAMLABS.com/Widgets/Chat-Box?token=" + FakeToken, true)]
    [InlineData("https://streamlabs.com/chat-box/v1/" + FakeToken, true)]
    [InlineData("https://streamlabs.com/widgets/chat-highlight?token=" + FakeToken, false)]
    [InlineData("https://streamlabs.com/alert-box/v3/chat-box0goal0abcdef0123456789", false)]
    [InlineData("https://example.com/widgets/chat-box/v1/" + FakeToken, false)]
    [InlineData("http://127.0.0.1:19620/widgets/chat-box/v1/" + FakeToken, false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void KnowsAStreamlabsChatBoxByItsAddress(string? url, bool chatBox)
    {
        Assert.Equal(chatBox, WebAddressSecrets.IsStreamlabsChatBox(url));
    }

    [Fact]
    public void ProtectRevealRoundTripIsIdempotentAndHidesPlainUrl()
    {
        var url = "https://streamlabs.com/alert-box/v3/" + FakeToken;
        var collection = Collection(url);

        WebAddressSecrets.ProtectCollection(collection);
        var settings = Settings(collection);
        Assert.Equal(string.Empty, settings["url"]!.GetValue<string>());
        Assert.True(settings["ss_url_private"]!.GetValue<bool>());
        Assert.Equal("Streamlabs alert box", settings["ss_url_label"]!.GetValue<string>());
        Assert.DoesNotContain(FakeToken, collection.ToJsonString(), StringComparison.Ordinal);
        var once = collection.ToJsonString();

        WebAddressSecrets.ProtectCollection(collection);
        Assert.Equal(once, collection.ToJsonString());

        WebAddressSecrets.RevealCollection(collection);
        Assert.Equal(url, Settings(collection)["url"]!.GetValue<string>());
    }

    [Fact]
    public void DecryptFailureLeavesFriendlyMessageAndNoUrl()
    {
        var collection = Collection("");
        var settings = Settings(collection);
        settings["ss_secret_url"] = "not-base64";
        settings["ss_url_label"] = "Streamlabs widget";

        WebAddressSecrets.RevealCollection(collection);

        Assert.Equal(string.Empty, settings["url"]!.GetValue<string>());
        Assert.Contains("couldn't be read on this PC", settings["ss_url_error"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static JsonObject Collection(string url) => new()
    {
        ["sources"] = new JsonArray(new JsonObject
        {
            ["id"] = "browser_source",
            ["name"] = "Alerts",
            ["settings"] = new JsonObject { ["url"] = url, ["width"] = 800, ["height"] = 600 },
        }),
    };

    private static JsonObject Settings(JsonObject collection) => collection["sources"]![0]!["settings"]!.AsObject();
}
