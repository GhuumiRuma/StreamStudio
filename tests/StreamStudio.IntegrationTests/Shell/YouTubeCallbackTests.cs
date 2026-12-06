using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using StreamStudio.App.Hosting;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.YouTube;
using StreamStudio.Core.Studio;

namespace StreamStudio.IntegrationTests.Shell;

public sealed class YouTubeCallbackTests
{
    [Fact]
    public async Task Callback_accepts_only_expected_host_and_single_parameters()
    {
        var account = new FakeAccount();
        var overlay = new FakeOverlay();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IYouTubeAccount>(account);
        builder.Services.AddSingleton<IOverlayInfo>(overlay);
        await using var app = builder.Build();
        app.MapYouTubeCallback();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        var address = new Uri(Assert.Single(addresses.Addresses));
        overlay.Port = address.Port;
        using var client = new HttpClient { BaseAddress = address };

        using var wrongHost = new HttpRequestMessage(HttpMethod.Get, "/auth/youtube/callback?state=s&code=c");
        wrongHost.Headers.Host = $"attacker.example:{address.Port}";
        using var rejected = await client.SendAsync(wrongHost);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        using var duplicate = await client.GetAsync("/auth/youtube/callback?state=s&state=t&code=c");
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(0, account.Calls);

        using var response = await client.GetAsync("/auth/youtube/callback?state=s&code=c");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal(("s", "c"), (account.State, account.Code));
        Assert.Equal(1, account.Calls);
        await app.StopAsync();
    }

    private sealed class FakeOverlay : IOverlayInfo
    {
        public string OverlayUrl => "";
        public int Port { get; set; }
        public bool PortChanged => false;
        public int ObsClientCount => 0;
        public int BrowserClientCount => 0;
        public event EventHandler? Changed;
        public void ResetOverlayLink() { }
    }

    private sealed class FakeAccount : IYouTubeAccount
    {
        public int Calls { get; private set; }
        public string? State { get; private set; }
        public string? Code { get; private set; }
        public YouTubeAccountStatus Status => new(ChannelConnection.Connecting);
        public YouTubeAppCredentials? SavedCredentials => null;
        public string? SelectedBroadcastId => null;
        public event EventHandler? Changed;
        public Task<bool> CompleteConnectAsync(string? state, string? code, CancellationToken cancellationToken = default)
        {
            Calls++;
            State = state;
            Code = code;
            return Task.FromResult(true);
        }
        public Uri? BeginConnect(string clientId, string clientSecret, Uri redirect) => throw new NotSupportedException();
        public void CancelConnect() => throw new NotSupportedException();
        public Task<bool> DisconnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<YouTubeBroadcast>> GetBroadcastsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SelectBroadcastAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
