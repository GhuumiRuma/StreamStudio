using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Obs;

/// <summary>An OBS profile (stream and output settings) on disk.</summary>
/// <param name="ConfigRoot">OBS's settings folder (%APPDATA%\obs-studio, or config\obs-studio in a portable OBS).</param>
/// <param name="Folder">The profile's folder (basic\profiles\&lt;name&gt;).</param>
/// <param name="Name">The profile's name as OBS shows it.</param>
public sealed record ObsProfileLocation(string ConfigRoot, string Folder, string Name)
{
    public string BasicIni => Path.Combine(Folder, ObsProfileFiles.BasicIniName);

    public string StreamEncoderJson => Path.Combine(Folder, ObsProfileFiles.StreamEncoderName);
}

/// <param name="Location">The profile OBS is using, or null when it can't be found.</param>
/// <param name="StaleTwitchSignIn">OBS's profile still holds a Twitch account sign-in (the cause of the "Failed to authenticate Twitch" message).</param>
/// <param name="Problem">Why Stream Studio can't read OBS's settings, in plain words, or null.</param>
public sealed record ObsProfileInfo(ObsProfileLocation? Location, bool StaleTwitchSignIn, string? Problem)
{
    public static ObsProfileInfo Unknown { get; } = new(null, false, null);
}

/// <summary>OBS's settings files: which profile is in use, and fixing the old Twitch sign-in.</summary>
public interface IObsProfile
{
    ObsProfileInfo Current { get; }

    event EventHandler? Changed;

    /// <summary>Reads OBS's settings files again. Never changes them.</summary>
    Task<ObsProfileInfo> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the old Twitch sign-in from OBS's profile, after backing the profile up. OBS rewrites that sign-in when it closes,
    /// so OBS is closed gracefully first and opened again afterwards (never while it streams or records).
    /// </summary>
    Task<ObsActionResult> FixTwitchSignInAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>Reading and changing OBS's profile files. Only ever write while OBS is closed: OBS saves basic.ini from memory when it exits.</summary>
internal static class ObsProfileFiles
{
    public const string BasicIniName = "basic.ini";
    public const string StreamEncoderName = "streamEncoder.json";

    /// <summary>The Twitch values OBS keeps for a signed-in account. Name, UUID and DockState are harmless and stay.</summary>
    internal static readonly string[] TwitchTokenKeys = ["RefreshToken", "Token", "ExpireTime", "ScopeVer"];

    /// <summary>The folder name of the profile OBS loads when it starts: user.ini (OBS 31+) first, then global.ini.</summary>
    public static string? ActiveProfileDir(string configRoot)
    {
        foreach (var file in new[] { "user.ini", "global.ini" })
        {
            var path = Path.Combine(configRoot, file);
            if (!File.Exists(path)) continue;
            var dir = IniDocument.Load(path).Get("Basic", "ProfileDir");
            if (!string.IsNullOrWhiteSpace(dir)) return dir.Trim();
        }

        return null;
    }

    public static string ProfilesFolder(string configRoot) => Path.Combine(configRoot, "basic", "profiles");

    /// <summary>The profile OBS loads when it starts, from its settings files.</summary>
    public static ObsProfileLocation? FindActive(string configRoot)
    {
        var dir = ActiveProfileDir(configRoot);
        if (dir is null || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var folder = Path.Combine(ProfilesFolder(configRoot), dir);
        return File.Exists(Path.Combine(folder, BasicIniName)) ? new ObsProfileLocation(configRoot, folder, NameOf(folder) ?? dir) : null;
    }

    /// <summary>The profile with this name (as OBS reports it), by reading each profile's [General] Name.</summary>
    public static ObsProfileLocation? FindByName(string configRoot, string name)
    {
        var profiles = ProfilesFolder(configRoot);
        if (!Directory.Exists(profiles)) return null;
        foreach (var folder in Directory.EnumerateDirectories(profiles))
        {
            if (string.Equals(NameOf(folder), name, StringComparison.Ordinal)) return new ObsProfileLocation(configRoot, folder, name);
        }

        return null;
    }

    private static string? NameOf(string folder)
    {
        var basic = Path.Combine(folder, BasicIniName);
        try
        {
            return File.Exists(basic) ? IniDocument.Load(basic).Get("General", "Name") : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static bool HasTwitchSignIn(IniDocument basic) => string.Equals(basic.Get("Auth", "Type")?.Trim(), "Twitch", StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes the Twitch sign-in ([Auth] Type and the Twitch tokens). Returns what changed.</summary>
    public static IReadOnlyList<IniChange> RemoveTwitchSignIn(IniDocument basic)
    {
        var changes = new List<IniChange>();
        if (!HasTwitchSignIn(basic)) return changes;
        if (basic.Remove("Auth", "Type") is { } type) changes.Add(type);
        foreach (var key in TwitchTokenKeys)
        {
            if (basic.Remove("Twitch", key) is { } change) changes.Add(change);
        }

        return changes;
    }

    /// <summary>
    /// Copies the whole profile folder to <c>backups\yyyyMMdd-HHmmss-reason\&lt;profile folder&gt;</c>, with a note saying how to put it back.
    /// Returns the backup folder.
    /// </summary>
    public static string Backup(ObsProfileLocation profile, string backupsDir, string reason, DateTimeOffset now)
    {
        var stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var target = Path.Combine(backupsDir, stamp + "-" + reason);
        for (var i = 2; Directory.Exists(target); i++) target = Path.Combine(backupsDir, stamp + "-" + reason + "-" + i.ToString(CultureInfo.InvariantCulture));
        var copy = Path.Combine(target, Path.GetFileName(profile.Folder.TrimEnd('\\', '/')));
        CopyFolder(profile.Folder, copy);
        File.WriteAllText(Path.Combine(target, "README.txt"), string.Join(Environment.NewLine,
            $"This is a copy of OBS's profile \"{profile.Name}\", made by Stream Studio on {now.ToLocalTime().ToString("f", CultureInfo.CurrentCulture)} before it changed OBS's settings ({reason}).",
            string.Empty,
            "To put it back by hand:",
            "  1. Close OBS.",
            $"  2. Copy everything in the \"{Path.GetFileName(copy)}\" folder here into:",
            $"     {profile.Folder}",
            "  3. Open OBS again.",
            string.Empty), new UTF8Encoding(false));
        return target;
    }

    private static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(Path.Combine(target, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write);
            input.CopyTo(output);
        }

        foreach (var folder in Directory.EnumerateDirectories(source)) CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
    }

    /// <summary>Reads a JSON file OBS wrote (streamEncoder.json); null when it doesn't exist or isn't valid.</summary>
    public static JsonObject? ReadJsonObject(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(stream) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Writes a file atomically (a temporary file, then a swap).</summary>
    public static void WriteAtomically(string path, string text)
    {
        var temp = path + ".streamstudio.tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}

internal sealed class ObsProfileService : IObsProfile, IDisposable
{
    private readonly IObsProcess _process;
    private readonly IObsConnection _obs;
    private readonly ISettingsService _settings;
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<ObsProfileService> _logger;
    private readonly object _lock = new();
    private ObsProfileInfo _current = ObsProfileInfo.Unknown;

    public ObsProfileService(IObsProcess process, IObsConnection obs, ISettingsService settings, AppPaths paths, TimeProvider time, ILogger<ObsProfileService> logger)
    {
        _process = process;
        _obs = obs;
        _settings = settings;
        _paths = paths;
        _time = time;
        _logger = logger;
        _obs.Connected += OnConnected;
        _obs.EventReceived += OnObsEvent;
    }

    public ObsProfileInfo Current { get { lock (_lock) return _current; } }

    public event EventHandler? Changed;

    public async Task<ObsProfileInfo> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObsProfileInfo next;
        try
        {
            next = await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Couldn't read OBS's profile.");
            next = new ObsProfileInfo(null, false, "Stream Studio couldn't read OBS's settings files.");
        }

        bool changed;
        lock (_lock)
        {
            changed = _current != next;
            _current = next;
        }

        if (changed)
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "An OBS profile listener failed.");
            }
        }

        return next;
    }

    /// <summary>The profile OBS is using: by the name OBS reports when connected, else from OBS's settings files.</summary>
    internal async Task<ObsProfileInfo> ReadAsync(CancellationToken cancellationToken)
    {
        if (_settings.Current.UsesBuiltInEngine()) return new ObsProfileInfo(null, false, ObsProcessManager.BuiltInEngineMessage);
        if (!ObsProcessManager.IsLocalHost(_settings.Current.Obs.Host)) return new ObsProfileInfo(null, false, "Stream Studio is connected to OBS on another computer, so it can't change OBS's settings files.");
        var configRoot = _process.FindConfigFolder();
        if (configRoot is null) return new ObsProfileInfo(null, false, _process.Refresh().Problem ?? "Stream Studio can't find OBS on this PC.");
        if (!Directory.Exists(configRoot)) return new ObsProfileInfo(null, false, "OBS hasn't saved any settings yet. Open OBS once, then try again.");

        ObsProfileLocation? location = null;
        if (_obs.IsConnected)
        {
            try
            {
                var list = await _obs.RequestAsync("GetProfileList", cancellationToken: cancellationToken).ConfigureAwait(false);
                if (ObsSources.ReadString(list, "currentProfileName") is { Length: > 0 } name) location = ObsProfileFiles.FindByName(configRoot, name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Couldn't ask OBS which profile it uses.");
            }
        }

        location ??= ObsProfileFiles.FindActive(configRoot);
        if (location is null) return new ObsProfileInfo(null, false, "Stream Studio couldn't find the OBS profile in use.");
        var basic = IniDocument.Load(location.BasicIni);
        return new ObsProfileInfo(location, ObsProfileFiles.HasTwitchSignIn(basic), null);
    }

    public async Task<ObsActionResult> FixTwitchSignInAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var info = await RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (info.Location is null) return ObsActionResult.Failure(info.Problem ?? "Stream Studio couldn't find OBS's settings.");
        if (!info.StaleTwitchSignIn) return ObsActionResult.Success("OBS isn't signed in to Twitch any more, so there's nothing to fix.");
        var before = info.Location;

        var result = await _process.RunWithObsClosedAsync(_ =>
        {
            // With OBS closed, its settings files say which profile it opens next: that's the one that shows the message.
            var profile = ObsProfileFiles.FindActive(before.ConfigRoot) ?? before;
            var basic = IniDocument.Load(profile.BasicIni);
            if (!ObsProfileFiles.HasTwitchSignIn(basic)) return Task.FromResult("OBS isn't signed in to Twitch any more, so there's nothing to fix.");
            var backup = ObsProfileFiles.Backup(profile, _paths.ObsBackupsDir, "twitch-sign-in", _time.GetUtcNow());
            var changes = ObsProfileFiles.RemoveTwitchSignIn(basic);
            basic.Save(profile.BasicIni);
            _logger.LogInformation("Removed the old Twitch sign-in from OBS profile {Profile} ({Count} values). Backup: {Backup}", profile.Name, changes.Count, backup);
            return Task.FromResult("Fixed. OBS won't show the Twitch sign-in message any more. A copy of OBS's old settings is in " + backup + ".");
        }, progress, cancellationToken).ConfigureAwait(false);

        await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    private void OnConnected(object? sender, EventArgs e) => _ = RefreshQuietlyAsync();

    private void OnObsEvent(object? sender, ObsEvent e)
    {
        if (e.EventType is "CurrentProfileChanged" or "ProfileListChanged") _ = RefreshQuietlyAsync();
    }

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't refresh OBS's profile.");
        }
    }

    public void Dispose()
    {
        _obs.Connected -= OnConnected;
        _obs.EventReceived -= OnObsEvent;
    }
}
