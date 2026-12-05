using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.Tests.Presentation.CloudLibrary;

/// <summary>Library files for the Cloud files tests. Each role gets the kind and type the library keeps it as, unless a test says otherwise.</summary>
internal static class CloudFilesSample
{
    public static readonly DateTimeOffset Noon = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    public static CloudAsset Asset(
        string id,
        string name = "File.mp4",
        CloudAssetRole role = CloudAssetRole.Recording,
        CloudAssetKind? kind = null,
        string? mime = null,
        long bytes = 1024,
        CloudAssetState state = CloudAssetState.Committed,
        DateTimeOffset? at = null)
    {
        var (keptKind, keptType) = role switch
        {
            CloudAssetRole.Sound => (CloudAssetKind.Audio, CloudFileFormats.Mp3),
            CloudAssetRole.Artwork => (CloudAssetKind.Image, CloudFileFormats.Png),
            _ => (CloudAssetKind.Video, CloudFileFormats.Mp4),
        };

        return new CloudAsset
        {
            AssetId = id,
            AssetVersion = 2,
            Kind = kind ?? keptKind,
            Role = role,
            Name = name,
            MimeType = mime ?? keptType,
            Bytes = bytes,
            Sha256 = new string('a', 64),
            State = state,
            CreatedAt = at ?? Noon,
        };
    }
}
