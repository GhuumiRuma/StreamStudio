using System.Text.RegularExpressions;

namespace StreamStudio.StorageBuddy.Core;

public sealed partial record StorageConnection
{
    public string TenantId { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ServiceAddress { get; init; } = "";
    public string ContainerName { get; init; } = "";

    public bool IsComplete => Problem(this) is null;

    public Uri ServiceUri
    {
        get
        {
            var address = ServiceAddress.Trim();
            return new Uri(address.EndsWith('/') ? address : address + "/", UriKind.Absolute);
        }
    }

    public static string? Problem(StorageConnection connection)
    {
        if (!Guid.TryParseExact(connection.TenantId.Trim(), "D", out _))
            return "Enter the directory (tenant) ID from your Microsoft app registration.";

        if (!Guid.TryParseExact(connection.ClientId.Trim(), "D", out _))
            return "Enter the application (client) ID from your Microsoft app registration.";

        if (!Uri.TryCreate(connection.ServiceAddress.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || uri.AbsolutePath != "/")
            return "Enter the storage account Blob service address, such as https://name.blob.core.windows.net.";

        if (!ContainerPattern().IsMatch(connection.ContainerName.Trim()))
            return "The container name must contain 3-63 lowercase letters, numbers, or single hyphens.";

        return null;
    }

    public StorageConnection Normalize() => this with
    {
        TenantId = TenantId.Trim(),
        ClientId = ClientId.Trim(),
        ServiceAddress = ServiceAddress.Trim().TrimEnd('/'),
        ContainerName = ContainerName.Trim()
    };

    [GeneratedRegex("^(?!.*--)[a-z0-9](?:[a-z0-9-]{1,61})[a-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerPattern();
}
