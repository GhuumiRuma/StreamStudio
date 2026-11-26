namespace StreamStudio.Core.Tools;

internal sealed record ToolSnapshot(ToolsStatus Status, string? MediaMtxPath, string? FfmpegPath, string? FfprobePath, bool IsReady, string? EngineRuntimeDirectory = null);
internal sealed class ToolFriendlyException(string friendlyMessage, Exception? inner = null) : Exception(friendlyMessage, inner) { public string FriendlyMessage { get; } = friendlyMessage; }

/// <param name="ZipEntry">A file in the zip, or a folder ending in "/" whose files are all unpacked (see <see cref="ToolPackage.KeepFolderFile"/>).</param>
/// <param name="OutputName">Where it goes, relative to the install folder.</param>
internal sealed record ToolEntry(string ZipEntry, string OutputName)
{
    public bool IsFolder => ZipEntry.EndsWith('/');
}

/// <param name="KeepFolderFile">For folder entries: which files (by path relative to the folder) to unpack. Null keeps all.</param>
internal sealed record ToolPackage(string Id, string DisplayName, string Version, string Url, long Length, string ZipSha256, IReadOnlyList<ToolEntry> Entries, string LicenseName, string SourceUrl, string HomepageUrl, Func<string, bool>? KeepFolderFile = null);

/// <param name="Sizes">File sizes when installed (missing in installs made before 0.3), for the quick check at startup.</param>
internal sealed record InstalledTool(string Version, string ZipSha256, Dictionary<string, string> Files, DateTimeOffset InstalledAt, Dictionary<string, long>? Sizes = null);
