using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using StreamStudio.CloudLibrary;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

// Every setting is required: with one missing the broker refuses to start instead of running open.
static string Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
    ? value
    : throw new InvalidOperationException($"{name} is required.");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(static _ => new CloudLibraryConnection
{
    Version = CloudLibraryConnection.CurrentVersion,
    TenantId = Setting("LIBRARY_TENANT_ID"),
    ClientId = Setting("LIBRARY_CLIENT_ID")
});
builder.Services.AddSingleton(static _ =>
{
    var tenant = Setting("LIBRARY_TENANT_ID");
    var clientId = Setting("LIBRARY_CLIENT_ID");
    var configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
        $"https://login.microsoftonline.com/{tenant}/v2.0/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true });
    return new OwnerAuthenticator(new TokenValidationParameters
    {
        ConfigurationManager = configuration,
        ValidIssuer = $"https://login.microsoftonline.com/{tenant}/v2.0",
        ValidAudiences = [clientId, $"api://{clientId}"],
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        RequireSignedTokens = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.FromMinutes(2),
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
    }, clientId, Setting("LIBRARY_OWNER_OBJECT_ID"));
});
builder.Services.AddSingleton(static _ =>
{
    var account = Setting("LIBRARY_STORAGE_ACCOUNT");
    var service = new BlobServiceClient(new Uri($"https://{account}.blob.core.windows.net"),
        new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = Environment.GetEnvironmentVariable("LIBRARY_MANAGED_IDENTITY_CLIENT_ID") }));
    return new StorageClients(service, service.GetBlobContainerClient(Environment.GetEnvironmentVariable("LIBRARY_CONTAINER") ?? "creator-library"));
});
builder.Services.AddSingleton<ILibraryCatalog>(static services =>
    new BlobLibraryCatalog(services.GetRequiredService<StorageClients>().Container));
builder.Services.AddSingleton<IObjectStore>(static services =>
{
    var clients = services.GetRequiredService<StorageClients>();
    return new BlobObjectStore(clients.Service, clients.Container, services.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton<LibraryService>();

builder.Build().Run();

internal sealed record StorageClients(BlobServiceClient Service, BlobContainerClient Container);
