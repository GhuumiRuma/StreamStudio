using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Engine;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;
using StreamStudio.Core.History;

namespace StreamStudio.Core.Tests.Logging;

/// <summary>The same Core registrations the app host uses: the services that logging, crash reports and undo depend on can be built.</summary>
public sealed class CoreRegistrationTests
{
    [Fact]
    public async Task BuildsTheLoggingAndProblemReportServices()
    {
        var root = Path.Combine(Path.GetTempPath(), "ss-core-di", Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var crashes = CrashReportWriter.CreateStandalone(paths);
        var services = new ServiceCollection();
        services.AddSingleton(paths);
        services.AddSingleton<ICrashReportWriter>(crashes);
        services.AddSingleton(TimeProvider.System);
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        services.AddStreamStudioMasking();
        services.AddStreamStudioStorage();
        services.AddStreamStudioUndo();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
        try
        {
            Assert.Same(crashes, provider.GetRequiredService<ICrashReportWriter>());
            Assert.NotNull(provider.GetRequiredService<PreviousRunNotice>());
            Assert.NotNull(provider.GetRequiredService<ILogRetention>());
            Assert.NotNull(provider.GetRequiredService<ILogHistory>());
            Assert.NotNull(provider.GetRequiredService<ISecretMasker>());
            Assert.NotNull(provider.GetRequiredService<ISettingsService>());
            Assert.Same(provider.GetRequiredService<SettingsService>(), provider.GetRequiredService<ISettingsService>());
            Assert.Same(provider.GetRequiredService<LayoutLibrary>(), provider.GetRequiredService<ILayoutLibrary>());
            Assert.Same(provider.GetRequiredService<FaceLookLibrary>(), provider.GetRequiredService<IFaceLookLibrary>());
            Assert.Same(provider.GetRequiredService<SecretStore>(), provider.GetRequiredService<ISecretStore>());
            Assert.NotNull(provider.GetRequiredService<ILogger<CoreRegistrationTests>>());
        }
        finally
        {
            await provider.DisposeAsync();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
