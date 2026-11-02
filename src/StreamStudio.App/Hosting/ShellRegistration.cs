using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StreamStudio.App.Shell;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Sounds;

namespace StreamStudio.App.Hosting;

public static class ShellRegistration
{
    public static IServiceCollection AddStreamStudioShell(this IServiceCollection services)
    {
        services.AddSingleton<FileDropService>();
        services.AddSingleton<IFileDropService>(sp => sp.GetRequiredService<FileDropService>());
        services.AddSingleton<IFilePickerService, WpfFilePickerService>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<ShellService>();
        services.AddSingleton<IShellService>(sp => sp.GetRequiredService<ShellService>());
        services.AddSingleton<IShellNavigationRegistry>(sp => sp.GetRequiredService<ShellService>());
        services.AddSingleton<WpfHotkeyService>();
        services.AddSingleton<IHotkeyService>(sp => sp.GetRequiredService<WpfHotkeyService>());
        services.AddSingleton<WpfChatWindowHost>();
        services.AddSingleton<IChatWindowHost>(sp => sp.GetRequiredService<WpfChatWindowHost>());
        services.AddSingleton<ChatWindowController>();
        services.AddSingleton<IChatWindow>(sp => sp.GetRequiredService<ChatWindowController>());
        services.AddSingleton<ChatWindowOnStream>();
        services.AddSingleton<IChatWindowOnStream>(sp => sp.GetRequiredService<ChatWindowOnStream>());
        services.AddSingleton<SoundKeys>();
        services.AddSingleton<ISoundKeys>(sp => sp.GetRequiredService<SoundKeys>());
        services.AddSingleton<WpfSoundboardWindowHost>();
        services.AddSingleton<ISoundboardWindowHost>(sp => sp.GetRequiredService<WpfSoundboardWindowHost>());
        services.AddSingleton<SoundboardWindowController>();
        services.AddSingleton<ISoundboardWindow>(sp => sp.GetRequiredService<SoundboardWindowController>());
        services.AddSingleton<TrayIconService>();
        services.AddHostedService(sp => sp.GetRequiredService<TrayIconService>());
        services.AddSingleton<CloseQuestions>();
        services.AddHostedService<StartupRunKeyService>();
        services.AddHostedService<HotkeyCoordinator>();
        // Registered after AddStreamStudioObs, so this replaces Core's always-visible default.
        services.AddSingleton<WpfAppVisibility>();
        services.AddSingleton<IAppVisibility>(sp => sp.GetRequiredService<WpfAppVisibility>());
        return services;
    }
}
