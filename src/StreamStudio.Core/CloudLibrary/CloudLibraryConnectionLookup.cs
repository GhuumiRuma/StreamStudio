using System.Net;
using System.Text.Json;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Fills in a library's sign-in details from its address alone, by asking the library itself. Sends no sign-in,
/// follows no redirect, and reads only a small answer.</summary>
public sealed class CloudLibraryConnectionLookup(HttpMessageHandler? handler = null)
{
    private const int MaxAnswerBytes = 4 * 1024;

    // The connection answer may gain fields later, so unlike the library calls it doesn't refuse unknown ones.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public async Task<CloudAccount> LookUpAsync(string address, CancellationToken cancellationToken)
    {
        var account = new CloudAccount { ServiceAddress = CloudAccount.AddressOnly(address)
            ?? throw new CloudLibraryException(CloudProblemKind.Invalid, "The library address should start with https:// and have nothing after the name.") };

        using var http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: handler is null)
        {
            BaseAddress = account.ServiceUri,
            Timeout = TimeSpan.FromSeconds(20)
        };

        byte[] answer;
        try
        {
            using var response = await http.GetAsync("library/connection", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new CloudLibraryException(CloudProblemKind.NotReady,
                    "That library needs its latest update before it can connect with just its address. Paste the whole setup code instead.");
            if (!response.IsSuccessStatusCode) throw Unreachable();
            answer = await ReadSmallAsync(response.Content, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw Unreachable();
        }

        CloudLibraryConnection? connection;
        try
        {
            connection = JsonSerializer.Deserialize<CloudLibraryConnection>(answer, Options);
        }
        catch (JsonException)
        {
            throw NotALibrary();
        }

        if (connection is null) throw NotALibrary();
        if (connection.Version != CloudLibraryConnection.CurrentVersion)
            throw new CloudLibraryException(CloudProblemKind.NotReady,
                "That library is newer than this version of Stream Studio. Update Stream Studio, or paste the whole setup code instead.");

        account = account with { TenantId = connection.TenantId?.Trim() ?? "", ClientId = connection.ClientId?.Trim() ?? "" };
        if (CloudAccount.Problem(account) is not null) throw NotALibrary();
        return account;
    }

    private static async Task<byte[]> ReadSmallAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaxAnswerBytes) throw NotALibrary();
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxAnswerBytes) throw NotALibrary();
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static CloudLibraryException Unreachable() =>
        new(CloudProblemKind.Unavailable, "That library can't be reached right now. Check the address, or paste the whole setup code instead.");

    private static CloudLibraryException NotALibrary() =>
        new(CloudProblemKind.Invalid, "That address isn't a Stream Studio library. Check it, or paste the whole setup code instead.");
}
