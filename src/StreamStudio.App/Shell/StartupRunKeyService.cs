using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

internal sealed class StartupRunKeyService(ISettingsService settings, ILogger<StartupRunKeyService> logger) : IHostedService
{
    private const string RunKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

    /// <summary>
    /// Velopack runs this from current\StreamStudio.exe just before it deletes the install folder, so
    /// "Start with Windows" doesn't leave a broken startup entry. A portable copy's entry is left alone.
    /// </summary>
    internal static void RemoveForUninstall(string? processPath)
    {
        try
        {
            if (processPath is null || RunKeyCommand.InstallRootFor(processPath) is not { } root) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(RunKeyCommand.ValueName) is string command && RunKeyCommand.PointsInto(command, root))
                key.DeleteValue(RunKeyCommand.ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Uninstall must carry on even if the startup entry can't be removed.
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        settings.Changed += OnSettingsChanged;
        Sync();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnSettingsChanged;
        return Task.CompletedTask;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Sync();

    private void Sync()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(StreamStudio.Core.Storage.AppPaths.DataRootVariable)))
        {
            logger.LogInformation("Skipping start-with-Windows sync because test data root is set.");
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;
            if (settings.Current.StartWithWindows && Environment.ProcessPath is { Length: > 0 } processPath)
                key.SetValue(RunKeyCommand.ValueName, RunKeyCommand.Format(RunKeyCommand.ResolveLaunchExe(processPath)), RegistryValueKind.String);
            else
                key.DeleteValue(RunKeyCommand.ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not update start with Windows setting"); }
    }
}
