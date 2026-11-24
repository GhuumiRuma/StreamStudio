using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Components;
using StreamStudio.App.Recording;
using StreamStudio.App.Shell;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Storage;

namespace StreamStudio.App.Hosting;

public static class ShellRegistration
{
    public static IServiceCollection AddStreamStudioShell(this IServiceCollection services)
    {
        services.AddScoped<IUiInterop, UiInterop>();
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
        services.AddSingleton<CameraWindowHost>();
        services.AddSingleton<ICameraWindowHost>(sp => sp.GetRequiredService<CameraWindowHost>());
        services.AddSingleton<CameraWindowController>();
        services.AddSingleton<ICameraWindow>(sp => sp.GetRequiredService<CameraWindowController>());
        if (FakeAudioDevices.Enabled(Environment.GetEnvironmentVariable))
        {
            // Only for the checks that run the real app: pretend devices that play known tones, so nothing real is listened to.
            services.AddSingleton<FakeAudioDevices>();
            services.AddSingleton<IAudioDeviceCatalog>(sp => sp.GetRequiredService<FakeAudioDevices>());
            services.AddSingleton<IAudioInputFactory>(sp => sp.GetRequiredService<FakeAudioDevices>());
            // The same copy plays nothing when Play is pressed in My recordings.
            services.AddSingleton<IRecordingOutput, SilentRecordingOutput>();
        }
        else
        {
            services.AddSingleton<NAudioAudioDevices>();
            services.AddSingleton<IAudioDeviceCatalog>(sp => sp.GetRequiredService<NAudioAudioDevices>());
            services.AddSingleton<IAudioInputFactory>(sp => sp.GetRequiredService<NAudioAudioDevices>());
            services.AddSingleton<IRecordingOutput, SoundPlayerOutput>();
        }

        services.AddSingleton<WpfRecorderWindowHost>();
        services.AddSingleton<IRecorderWindowHost>(sp => sp.GetRequiredService<WpfRecorderWindowHost>());
        services.AddSingleton<SoundRecorder>();
        services.AddSingleton<ISoundRecorder>(sp => sp.GetRequiredService<SoundRecorder>());
        services.AddSingleton<RecordingPlayer>();
        services.AddSingleton<IRecordingPlayer>(sp => sp.GetRequiredService<RecordingPlayer>());
        services.AddSingleton<VoiceClips>();
        services.AddSingleton<IVoiceClips>(sp => sp.GetRequiredService<VoiceClips>());
        services.AddHostedService(sp => sp.GetRequiredService<VoiceClips>());
        services.AddSingleton<IReelForgeEditor, ReelForgeEditor>();
        services.AddSingleton<IMagicMirrorWindow, MagicMirrorWindowHost>();
        services.AddSingleton<TrayIconService>();
        services.AddHostedService(sp => sp.GetRequiredService<TrayIconService>());
        services.AddSingleton(sp => new CloseQuestions(CloseMessageBox.Ask, sp.GetService<TimeProvider>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<CloseQuestions>>()));
        services.AddHostedService<StartupRunKeyService>();
        services.AddHostedService<HotkeyCoordinator>();
        // Registered after AddStreamStudioObs, so this replaces Core's always-visible default.
        services.AddSingleton<WpfAppVisibility>();
        services.AddSingleton<IAppVisibility>(sp => sp.GetRequiredService<WpfAppVisibility>());
        services.AddSingleton(sp => new MainWindow(
            sp,
            sp.GetRequiredService<AppPaths>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IRelayEngine>(),
            sp.GetRequiredService<IFileDropService>(),
            sp.GetRequiredService<CloseQuestions>(),
            sp.GetRequiredService<ILogger<MainWindow>>(),
            sp.GetService<IObsController>(),
            sp.GetService<WpfAppVisibility>(),
            sp.GetService<IOfflineRecording>(),
            sp.GetService<IEnginePreview>(),
            sp.GetService<TrayIconService>()));
        return services;
    }
}
