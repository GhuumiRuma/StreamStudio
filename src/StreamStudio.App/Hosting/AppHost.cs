using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.FluentUI.AspNetCore.Components;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Presentation;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;
using StreamStudio.Core.Chat;
using StreamStudio.Core.History;
using StreamStudio.Overlay;

namespace StreamStudio.App.Hosting;

/// <summary>
/// One process, one DI container: a slim ASP.NET Core host runs the local overlay server (Kestrel on
/// 127.0.0.1) and the WPF window's BlazorWebView resolves its services from the same provider.
/// </summary>
public static class AppHost
{
    public static WebApplication Build(string[] args, AppPaths paths, ICrashReportWriter? crashes = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = typeof(AppHost).Assembly.GetName().Name,
        });

        // Only the masked sinks from AddStreamStudioLogging: nothing may write unmasked text anywhere.
        builder.Logging.ClearProviders();
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("System", LogLevel.Warning);
        builder.Logging.AddStreamStudioLogging(paths);

        // Kestrel options are resolved when the server starts, so the saved overlay port can come from settings.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, OverlayRegistration.SelectPort(options.ApplicationServices));
        });

        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton<ICrashReportWriter>(crashes ?? CrashReportWriter.CreateStandalone(paths));
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(1));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddStreamStudioMasking();
        builder.Services.AddStreamStudioStorage();
        builder.Services.AddStreamStudioCloudLibrary();
        builder.Services.AddStreamStudioTools();
        builder.Services.AddStreamStudioRelay();
        builder.Services.AddStreamStudioEngine();
        builder.Services.AddStreamStudioObs();
        builder.Services.AddStreamStudioChat();
        builder.Services.AddStreamStudioPlatforms();
        builder.Services.AddStreamStudioOverlay();
        builder.Services.AddStreamStudioAlerts();
        builder.Services.AddStreamStudioShell();
        builder.Services.AddStreamStudioUndo();
        builder.Services.AddStreamStudioPresentation();

        builder.Services.AddWpfBlazorWebView();
        builder.Services.AddFluentUIComponents();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif

        var app = builder.Build();
        app.UseWebSockets();
        app.MapStreamStudioOverlay();
        app.MapKickCallback();
        app.MapYouTubeCallback();
        return app;
    }
}
