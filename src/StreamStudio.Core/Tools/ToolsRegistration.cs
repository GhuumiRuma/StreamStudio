using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using StreamStudio.Core.Processes;

namespace StreamStudio.Core.Tools;

public static class ToolsRegistration
{
    /// <summary>Registers <see cref="IToolsManager"/>, <see cref="IToolLocator"/> and <see cref="IEngineRuntimeLocator"/> (one shared instance).</summary>
    public static IServiceCollection AddStreamStudioTools(this IServiceCollection services)
    {
        services.AddSingleton<HttpClient>();
        services.TryAddSingleton<HelperProcesses>();
        services.AddSingleton<ToolsManager>();
        services.AddSingleton<IToolsManager>(sp => sp.GetRequiredService<ToolsManager>());
        services.AddSingleton<IToolLocator>(sp => sp.GetRequiredService<ToolsManager>());
        services.AddSingleton<IEngineRuntimeLocator>(sp => sp.GetRequiredService<ToolsManager>());
        services.AddSingleton<IHostedService>(sp => new ToolsStartupHostedService(sp.GetRequiredService<ToolsManager>()));
        return services;
    }
}
