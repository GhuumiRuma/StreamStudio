using System.Diagnostics.CodeAnalysis;
using System.Text;
using StreamStudio.Core.Presentation.FaceLooks;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.FaceLooks;

/// <summary>A look in a file, to share with a friend or to open in ReelForge. It is the same JSON ReelForge reads and writes.</summary>
public static class FaceLookFiles
{
    /// <summary>The filter for the file pickers.</summary>
    public const string PickerFilter = "Makeup looks (*.json)|*.json";

    // Anything longer than three bytes for every character a look file may hold can't be one, so it isn't even read.
    private const long MaxBytes = 3L * FaceLook.MaxJsonLength + 3;

    // Names Windows documents as reserved, with or without an extension after them: a file can't safely be saved under one.
    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// Reads a look from a file. A look with no name of its own is named after the file. When it can't be read,
    /// <paramref name="problem"/> says why in plain words.
    /// </summary>
    public static bool TryRead(string path, [NotNullWhen(true)] out FaceLook? look, out string problem)
    {
        look = null;
        problem = string.Empty;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                problem = FaceLookWords.FileMissing;
                return false;
            }

            if (info.Length > MaxBytes)
            {
                problem = FaceLookWords.FileTooBig;
                return false;
            }

            var text = File.ReadAllText(path, Encoding.UTF8);
            if (text.Length > FaceLook.MaxJsonLength)
            {
                problem = FaceLookWords.FileTooBig;
                return false;
            }

            if (!FaceLook.TryParse(text, out var parsed))
            {
                problem = FaceLookWords.FileNotALook;
                return false;
            }

            if (parsed.Name.Length == 0)
            {
                parsed.Name = Path.GetFileNameWithoutExtension(path);
            }

            look = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = FaceLookWords.FileCantOpen;
            return false;
        }
    }

    /// <summary>Writes a look to a file, replacing what was there. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it can't.</summary>
    public static void Write(string path, FaceLook look)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(look);

        // A look with no name goes out under the name of its file, so the other app doesn't have to invent one.
        if (look.Name.Length == 0 && Path.GetFileNameWithoutExtension(path) is { Length: > 0 } fileName)
        {
            look = look.Clone();
            look.Name = fileName;
        }

        File.WriteAllText(path, look.ToJson(indented: true), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// A file name to offer when saving a look: its name without anything Windows doesn't allow. A name Windows keeps
    /// for itself ("CON") gets "My " in front.
    /// </summary>
    public static string SuggestedFileName(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(look.Name.Select(c => Array.IndexOf(invalid, c) >= 0 ? ' ' : c).ToArray());
        var name = string.Join(' ', safe.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
        if (name.Length == 0)
        {
            name = "My look";
        }
        else if (IsDeviceName(name))
        {
            name = "My " + name;
        }

        return name + ".json";
    }

    // Only what comes before the first dot counts, and spaces before that dot don't: "CON.txt" and "CON .txt" are both "CON".
    private static bool IsDeviceName(string name) => DeviceNames.Contains(name.Split('.', 2)[0].TrimEnd());
}
