using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StreamStudio.Core.Platforms.Kick;
using StreamStudio.Core.Studio;

namespace StreamStudio.App.Hosting;

internal static class KickCallback
{
    public static void MapKickCallback(this IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/kick/callback", async (HttpContext context, IKickAccount account, IOverlayInfo overlay) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            var host = context.Request.Host;
            if (!string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || host.Port != overlay.Port || context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)
                || context.Request.Query["state"].Count != 1 || context.Request.Query["code"].Count > 1)
                return Results.BadRequest();

            var success = await account.CompleteConnectAsync(context.Request.Query["state"].ToString(),
                context.Request.Query["code"].ToString());
            return Results.Content(success
                ? "Kick is connected. You can close this tab and return to Stream Studio."
                : "Kick sign-in didn't finish. Return to Stream Studio to try again.", "text/plain; charset=utf-8");
        });
    }
}
