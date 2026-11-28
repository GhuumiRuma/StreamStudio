using System.Net;
using System.Text;
using StreamStudio.KickWebhook;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickPublicKeyTests
{
    [Fact]
    public async Task Reads_the_public_key_from_Kicks_response_and_caches_it()
    {
        var handler = new KeyHandler("{\"data\":{\"public_key\":\"test key\"}}");
        var keys = new KickPublicKey(new HttpClient(handler));

        Assert.Equal("test key", await keys.GetAsync(CancellationToken.None));
        Assert.Equal("test key", await keys.GetAsync(CancellationToken.None));
        Assert.Equal(1, handler.Requests);
        Assert.Equal("https://api.kick.com/public/v1/public-key", handler.Address);
    }

    [Fact]
    public async Task Missing_key_is_an_explicit_failure()
    {
        var keys = new KickPublicKey(new HttpClient(new KeyHandler("{\"data\":{}}")));
        await Assert.ThrowsAsync<InvalidDataException>(() => keys.GetAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oversized_public_key_response_is_rejected(bool unknownLength)
    {
        var keys = new KickPublicKey(new HttpClient(new KeyHandler(new string('x', 32 * 1024 + 1), unknownLength)));
        await Assert.ThrowsAsync<InvalidDataException>(() => keys.GetAsync(CancellationToken.None));
    }

    private sealed class KeyHandler(string body, bool unknownLength = false) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public string? Address { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Address = request.RequestUri?.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = unknownLength ? new UnknownLengthContent(body) : new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class UnknownLengthContent(string body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(body)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
