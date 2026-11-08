using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Storage;

/// <summary>Saves a finished emote as the three PNG sizes Twitch asks for, in a folder she can open and upload from.</summary>
public interface IEmoteExporter
{
    /// <summary>The folder emote sets are saved under (created on first save).</summary>
    string RootFolder { get; }

    /// <summary>Saves one picture per size in <see cref="EmoteRules.Sizes"/> (PNG, or GIF when <paramref name="animated"/>). Never throws for bad input: returns a plain-language error instead.</summary>
    EmoteExportResult Save(string name, IReadOnlyDictionary<int, byte[]> imageBySize, bool animated = false);
}

public sealed record EmoteExportResult(string? Folder, IReadOnlyList<string> Files, string? Error)
{
    public bool Success => Folder is not null;

    public static EmoteExportResult Fail(string error) => new(null, [], error);
}

/// <summary>Twitch's emote file rules, kept in one place so the page and the exporter agree.</summary>
public static class EmoteRules
{
    public static readonly IReadOnlyList<int> Sizes = [28, 56, 112];
    public const long MaxBytes = 1024 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly byte[] GifSignature = [(byte)'G', (byte)'I', (byte)'F', (byte)'8'];

    public static bool IsGif(ReadOnlySpan<byte> bytes) => bytes.Length > GifSignature.Length && bytes[..GifSignature.Length].SequenceEqual(GifSignature);

    public static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.Length > PngSignature.Length && bytes[..PngSignature.Length].SequenceEqual(PngSignature);

    /// <summary>A name that is safe as a folder and file name: letters and digits only, never empty.</summary>
    public static string SafeName(string? name)
    {
        var letters = (name ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Take(40).ToArray();
        return letters.Length == 0 ? "emote" : new string(letters);
    }
}

internal sealed class EmoteExporter(string rootFolder, ILogger<EmoteExporter> logger) : IEmoteExporter
{
    public EmoteExporter(ILogger<EmoteExporter> logger)
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Stream Studio emotes"), logger)
    {
    }

    public string RootFolder { get; } = rootFolder;

    public EmoteExportResult Save(string name, IReadOnlyDictionary<int, byte[]> imageBySize, bool animated = false)
    {
        ArgumentNullException.ThrowIfNull(imageBySize);
        foreach (var size in EmoteRules.Sizes)
        {
            if (!imageBySize.TryGetValue(size, out var bytes) || !(animated ? EmoteRules.IsGif(bytes) : EmoteRules.IsPng(bytes)))
            {
                return EmoteExportResult.Fail("The emote picture couldn't be made. Try choosing the area again.");
            }

            if (bytes.Length > EmoteRules.MaxBytes)
            {
                return EmoteExportResult.Fail("That emote is too big for Twitch (1 MB). Try a simpler picture.");
            }
        }

        try
        {
            var safe = EmoteRules.SafeName(name);
            var folder = Path.Combine(RootFolder, safe);
            var suffix = 2;
            while (Directory.Exists(folder))
            {
                folder = Path.Combine(RootFolder, safe + "-" + suffix++);
            }

            Directory.CreateDirectory(folder);
            var files = new List<string>();
            foreach (var size in EmoteRules.Sizes)
            {
                var path = Path.Combine(folder, $"{safe}-{size}{(animated ? ".gif" : ".png")}");
                File.WriteAllBytes(path, imageBySize[size]);
                files.Add(path);
            }

            return new EmoteExportResult(folder, files, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not save an emote.");
            return EmoteExportResult.Fail("Couldn't save the emote. Check that your Pictures folder can be written to and try again.");
        }
    }
}
