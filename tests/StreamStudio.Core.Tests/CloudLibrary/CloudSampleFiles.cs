using System.Text;

namespace StreamStudio.Core.Tests.CloudLibrary;

/// <summary>The first bytes of each kind of file the cloud library meets, which is all the library's checks read. The
/// <c>salt</c> makes two samples of one kind differ, so the library's "already stored" check doesn't merge them.</summary>
internal static class CloudSampleFiles
{
    public static byte[] Mp4(byte salt = 0) => [0, 0, 0, 0x18, .. "ftypmp42"u8, 0, 0, 0, 0, salt];

    public static byte[] Mp3(byte salt = 0) => [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 0, salt];

    /// <summary>An MP3 with no tag in front of it, which starts straight with a frame header.</summary>
    public static byte[] Mp3Frame(byte salt = 0) => [0xFF, 0xFB, 0x90, 0x00, salt];

    /// <summary>Sound in an ADTS stream. It starts like an MP3 frame, but it isn't one.</summary>
    public static byte[] Aac(byte salt = 0) => [0xFF, 0xF1, 0x50, 0x80, salt];

    /// <summary>Sound in MPEG audio layer II. It starts like an MP3 frame, which is layer III, but it isn't one.</summary>
    public static byte[] Mp2Frame(byte salt = 0) => [0xFF, 0xFD, 0x90, 0x00, salt];

    public static byte[] Wav(byte salt = 0) => [.. "RIFF"u8, 0x24, 0, 0, 0, .. "WAVE"u8, .. "fmt "u8, 1, 2, 3, salt];

    public static byte[] Ogg(byte salt = 0) => [.. "OggS"u8, 0, 2, 0, 0, 0, 0, 0, 0, salt];

    public static byte[] Webm(byte salt = 0) => [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0, 0, 0, 0, salt];

    public static byte[] Png(byte salt = 0) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, salt];

    public static byte[] Jpeg(byte salt = 0) => [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, salt];

    public static byte[] Gif(byte salt = 0) => [.. "GIF89a"u8, 1, 0, 1, 0, salt];

    /// <summary>A still picture: a plain lossy WebP, which has no extended header to hold an animation flag.</summary>
    public static byte[] WebpStill(byte salt = 0) => Webp("VP8 ", 0x00, salt);

    /// <summary>An animated picture: an extended header with its animation flag set.</summary>
    public static byte[] WebpAnimated(byte salt = 0) => Webp("VP8X", 0x02, salt);

    /// <param name="chunk">The four letters at byte 12, which say how the rest is laid out.</param>
    /// <param name="flags">The byte at 20. In an extended header (<c>VP8X</c>) its second bit says the picture is animated.</param>
    public static byte[] Webp(string chunk, byte flags, byte salt = 0) =>
        [.. "RIFF"u8, 0x1E, 0, 0, 0, .. "WEBP"u8, .. Encoding.ASCII.GetBytes(chunk), 10, 0, 0, 0, flags, 0, 0, 0, 0, 0, 0, salt];

    /// <summary>A sample by name, for tests that run once for each kind.</summary>
    public static byte[] Named(string kind, byte salt = 0) => kind switch
    {
        "mp4" => Mp4(salt),
        "mp3" => Mp3(salt),
        "mp3-frame" => Mp3Frame(salt),
        "aac" => Aac(salt),
        "mp2-frame" => Mp2Frame(salt),
        "wav" => Wav(salt),
        "ogg" => Ogg(salt),
        "webm" => Webm(salt),
        "png" => Png(salt),
        "jpeg" => Jpeg(salt),
        "gif" => Gif(salt),
        "webp" => WebpStill(salt),
        "webp-animated" => WebpAnimated(salt),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "There is no sample of that kind.")
    };
}
