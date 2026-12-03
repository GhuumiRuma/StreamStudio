using System.Text.RegularExpressions;

namespace StreamStudio.CloudLibrary;

/// <summary>The limits and checks both sides apply, so a bad request is refused before any byte moves.</summary>
public static partial class CloudLibraryRules
{
    public const long LimitBytes = 1024L * 1024 * 1024 * 1024;

    /// <summary>One file can't be bigger than this, so a single upload can't use the whole library.</summary>
    public const long MaxAssetBytes = 64L * 1024 * 1024 * 1024;

    public const int MaxNameLength = 200;

    public const int MaxAssets = 20_000;

    /// <summary>A block is 8 MiB, so the largest file (64 GiB) needs 8,192 blocks, well under Azure's 50,000.</summary>
    public const int BlockBytes = 8 * 1024 * 1024;

    public static readonly TimeSpan GrantLifetime = TimeSpan.FromHours(1);

    public static readonly TimeSpan ReservationLifetime = TimeSpan.FromDays(2);

    public static bool IsAssetId(string? value) => value is { Length: > 0 and <= 64 } && AssetIdPattern().IsMatch(value);

    public static bool IsSha256(string? value) => value is { Length: 64 } && Sha256Pattern().IsMatch(value);

    /// <summary>A problem with the request, in plain words, or null when it is acceptable.</summary>
    public static string? Check(StartUploadRequest? request)
    {
        if (request is null) return "The upload request is missing.";
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > MaxNameLength
            || request.Name.Any(char.IsControl))
            return "The file name isn't usable.";
        if (request.Bytes is < 1 or > MaxAssetBytes) return "The file is empty or too large.";
        if (!IsSha256(request.Sha256)) return "The file's checksum is missing.";
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Role)) return "The kind of file isn't supported.";
        if (!RoleMatchesKind(request.Role, request.Kind)) return "The file's use doesn't match its kind.";
        if (!MimeAllowed(request.Kind, request.MimeType)) return "That file format isn't supported.";
        return null;
    }

    public static bool RoleMatchesKind(CloudAssetRole role, CloudAssetKind kind) => role switch
    {
        CloudAssetRole.Recording or CloudAssetRole.Clip or CloudAssetRole.Export => kind == CloudAssetKind.Video,
        CloudAssetRole.Sound => kind == CloudAssetKind.Audio,
        CloudAssetRole.Artwork => kind is CloudAssetKind.Image or CloudAssetKind.Video,
        _ => false
    };

    /// <summary>Only formats Stream Studio can already handle. Video is MP4 (and WebM for stickers); nothing executable or scriptable.</summary>
    public static bool MimeAllowed(CloudAssetKind kind, string? mimeType) => kind switch
    {
        CloudAssetKind.Video => mimeType is "video/mp4" or "video/webm",
        CloudAssetKind.Audio => mimeType is "audio/wav" or "audio/mpeg" or "audio/ogg",
        CloudAssetKind.Image => mimeType is "image/png" or "image/jpeg" or "image/gif" or "image/webp",
        _ => false
    };

    /// <summary>The object name inside the private container. It is built from the asset ID alone, never from a file name.</summary>
    public static string BlobName(string assetId, int version) => $"assets/{assetId}/v{version}";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex AssetIdPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();
}
