using System.Net;
using System.Text;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Extensions.SignalRService;
using Microsoft.Azure.Functions.Worker.Http;

namespace StreamStudio.KickWebhook;

internal sealed class KickNegotiate
{
    [Function("KickNegotiate")]
    public async Task<HttpResponseData> NegotiateAsync(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "kick/negotiate")] HttpRequestData request,
        [SignalRConnectionInfoInput(HubName = "kickchat")] string connectionInfo)
    {
        var response = request.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "application/json");
        response.Headers.Add("Cache-Control", "no-store");
        await response.WriteStringAsync(connectionInfo, Encoding.UTF8);
        return response;
    }
}
