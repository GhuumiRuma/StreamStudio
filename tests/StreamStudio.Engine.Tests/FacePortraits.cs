using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The public-domain portraits some tests look at. They aren't kept in the repository: STREAMSTUDIO_TEST_FACES names
/// the folder holding them as raw pixels (a width and a height as two 32-bit numbers, then red, green, blue, alpha for
/// each pixel), and the tests skip when it isn't set.
/// </summary>
internal static class FacePortraits
{
    public const string FolderVariable = "STREAMSTUDIO_TEST_FACES";

    /// <summary>The folder to write pictures to when changing the shapes, if one is named; otherwise null.</summary>
    public static string? OutputFolder
    {
        get
        {
            var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FACES_OUT");
            if (string.IsNullOrWhiteSpace(folder))
            {
                return null;
            }

            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>The folder with the portraits, or skips the test.</summary>
    public static string Folder(string name)
    {
        var folder = Environment.GetEnvironmentVariable(FolderVariable);
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, name + ".tap.rgba")),
            $"Set {FolderVariable} to the folder with the portraits.");
        return folder!;
    }

    /// <param name="kind">"full" for the picture as it is, "tap" for the smaller one the effect looks at.</param>
    public static TapImage Read(string folder, string name, string kind)
    {
        var bytes = File.ReadAllBytes(Path.Combine(folder, $"{name}.{kind}.rgba"));
        var width = BitConverter.ToInt32(bytes, 0);
        var height = BitConverter.ToInt32(bytes, 4);
        var image = new TapImage(width, height);
        image.Begin(width, height);
        Buffer.BlockCopy(bytes, 8, image.Pixels, 0, width * height * 4);
        return image;
    }
}
