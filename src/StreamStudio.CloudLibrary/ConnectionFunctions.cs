using System.Net;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace StreamStudio.CloudLibrary;

/// <summary>Tells an app that has only the library address which Microsoft sign-in to use. Anyone may ask: the IDs aren't
/// secret, and every library call still needs the owner's own sign-in.</summary>
internal sealed class ConnectionFunctions(CloudLibraryConnection connection)
{
    [Function("LibraryConnection")]
    public async Task<HttpResponseData> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "library/connection")] HttpRequestData request)
    {
        var response = request.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        response.Headers.Add("Cache-Control", "no-store");
        await response.WriteStringAsync(JsonSerializer.Serialize(connection, CloudLibraryJson.Options));
        return response;
    }
}
