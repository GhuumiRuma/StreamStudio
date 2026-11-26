using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

/// <summary>The saved states as the app registers them: stopping the app writes what's still waiting, and settings save to the very end.</summary>
public sealed class StorageRegistrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-storage-di-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Stopping_the_app_writes_studio_and_ShallotStudio_changes_that_were_still_waiting()
    {
        var paths = Paths();
        await using var provider = Build(paths);
        provider.GetRequiredService<IStudioService>().Update(StudioAreas.Chat, s => s.Chat.Channel = "examplechannel");
        provider.GetRequiredService<IShallotService>().Update(s => s.BroadcastName = "Evening news");
        Assert.False(File.Exists(paths.StudioFile));
        Assert.False(File.Exists(paths.ShallotFile));

        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StopAsync(CancellationToken.None);
        }

        Assert.Contains("examplechannel", File.ReadAllText(paths.StudioFile));
        Assert.Contains("Evening news", File.ReadAllText(paths.ShallotFile));
    }

    [Fact]
    public async Task Settings_keep_saving_after_the_app_has_let_go_of_its_services()
    {
        var paths = Paths();
        var provider = Build(paths);
        var settings = provider.GetRequiredService<ISettingsService>();
        await provider.DisposeAsync();

        settings.Update(s => s.Overlay.Port = 27645);

        Assert.Equal(27645, settings.Current.Overlay.Port);
        Assert.Contains("\"port\": 27645", File.ReadAllText(paths.SettingsFile));
    }

    private AppPaths Paths()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        return paths;
    }

    private static ServiceProvider Build(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddSingleton(paths);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddLogging();
        services.AddStreamStudioStorage();
        return services.BuildServiceProvider();
    }
}
