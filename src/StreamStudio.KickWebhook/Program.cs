using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Azure.Storage.Blobs;
using Microsoft.Azure.SignalR.Management;
using StreamStudio.KickWebhook;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();
builder.Services.AddSingleton(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
{
    Timeout = TimeSpan.FromSeconds(10)
});
builder.Services.AddSingleton<KickPublicKey>();
builder.Services.AddSingleton(static _ =>
{
    var storage = Environment.GetEnvironmentVariable("AzureWebJobsStorage")
        ?? throw new InvalidOperationException("AzureWebJobsStorage is required for delivery receipts.");
    return new BlobContainerClient(storage, KickDeliveryStore.ContainerName);
});
builder.Services.AddSingleton<IKickDeliveryStore, KickDeliveryStore>();
builder.Services.AddSingleton(static _ =>
{
    var endpoint = Environment.GetEnvironmentVariable("AzureSignalRConnectionString__serviceUri")
        ?? throw new InvalidOperationException("The SignalR service URI is required.");
    var clientId = Environment.GetEnvironmentVariable("AzureSignalRConnectionString__clientId")
        ?? throw new InvalidOperationException("The SignalR managed identity is required.");
    return new ServiceManagerBuilder().WithOptions(options =>
        options.ConnectionString = $"Endpoint={endpoint};AuthType=azure.msi;ClientId={clientId};Version=1.0;")
        .BuildServiceManager();
});
builder.Services.AddSingleton<IKickMessageSender, KickSignalRSender>();
builder.Services.AddSingleton<KickDelivery>();

builder.Build().Run();
