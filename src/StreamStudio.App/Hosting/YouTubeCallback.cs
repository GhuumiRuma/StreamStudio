using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StreamStudio.Core.Platforms.YouTube;
using StreamStudio.Core.Studio;

namespace StreamStudio.App.Hosting;

internal static class YouTubeCallback
{
    public static void MapYouTubeCallback(this IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/youtube/callback", async (HttpContext context, IYouTubeAccount account, IOverlayInfo overlay) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            var host = context.Request.Host;
            if (!string.Equals(host.Host, "127.0.0.1", StringComparison.Ordinal)
                || host.Port != overlay.Port || context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)
                || context.Request.Query["state"].Count != 1 || context.Request.Query["code"].Count > 1)
                return Results.BadRequest();

            var success = await account.CompleteConnectAsync(context.Request.Query["state"].ToString(),
                context.Request.Query["code"].ToString());
            return Results.Content(success
                ? "YouTube is connected. You can close this tab and return to Stream Studio."
                : "YouTube sign-in didn't finish. Return to Stream Studio to try again.", "text/plain; charset=utf-8");
        });
    }
}
