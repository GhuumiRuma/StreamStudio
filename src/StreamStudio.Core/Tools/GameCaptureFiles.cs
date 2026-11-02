using System.IO.Compression;
using System.Security.Cryptography;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.Core.Tools;

internal enum GameCaptureFilesState
{
    /// <summary>All eight files are there and match their pinned fingerprints.</summary>
    Ready,

    /// <summary>None are there yet (engines installed by Stream Studio 0.3 didn't include them).</summary>
    Missing,

    /// <summary>Some are missing or don't match.</summary>
    Damaged,
}

/// <summary>
/// Game capture's hook files (see <see cref="GameCaptureFilePins"/>) in the built-in engine's runtime folder. They're
/// kept out of the engine's installed.json, so engines installed before game capture existed stay valid, and are
/// checked against their own pins instead.
/// </summary>
internal static class GameCaptureFiles
{
    public static GameCaptureFilesState Check(string runtimeDirectory) => Check(runtimeDirectory, GameCaptureFilePins.Files);

    /// <param name="files">The pinned files (tests use made-up ones).</param>
    public static GameCaptureFilesState Check(string runtimeDirectory, IReadOnlyList<GameCaptureFile> files)
    {
        var present = 0;
        foreach (var file in files)
        {
            var path = GameCaptureFilePins.InstalledPath(runtimeDirectory, file);
            if (!File.Exists(path))
            {
                continue;
            }

            present++;
            if (!GameCaptureFilePins.Matches(path, file))
            {
                return GameCaptureFilesState.Damaged;
            }
        }

        return present == files.Count ? GameCaptureFilesState.Ready
            : present == 0 ? GameCaptureFilesState.Missing
            : GameCaptureFilesState.Damaged;
    }

    /// <summary>
    /// Copies the pinned files out of the OBS zip into the runtime folder. Each file is written next to its
    /// destination first and only moved into place once its size and fingerprint match, so a game is never handed a
    /// half-written or unknown hook.
    /// </summary>
    /// <returns>How many files were written (files that already match are left alone).</returns>
    /// <exception cref="InvalidDataException">The zip doesn't have the pinned files.</exception>
    public static Task<int> InstallFromArchiveAsync(ZipArchive archive, string runtimeDirectory, CancellationToken cancellationToken) =>
        InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFilePins.Files, cancellationToken);

    /// <inheritdoc cref="InstallFromArchiveAsync(ZipArchive, string, CancellationToken)"/>
    public static async Task<int> InstallFromArchiveAsync(ZipArchive archive, string runtimeDirectory, IReadOnlyList<GameCaptureFile> files, CancellationToken cancellationToken)
    {
        var written = 0;
        foreach (var file in files)
        {
            var destination = GameCaptureFilePins.InstalledPath(runtimeDirectory, file);
            if (GameCaptureFilePins.Matches(destination, file))
            {
                continue;
            }

            var entry = archive.GetEntry(GameCaptureFilePins.ZipFolder + file.Name)
                ?? throw new InvalidDataException($"The engine package has no {file.Name}.");
            if (entry.Length != file.Length)
            {
                throw new InvalidDataException($"{file.Name} in the engine package isn't the expected size.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temp = destination + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long length = 0;
                var buffer = new byte[64 * 1024];
                await using (var input = await entry.OpenAsync(cancellationToken).ConfigureAwait(false))
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        length += read;
                        if (length > file.Length)
                        {
                            throw new InvalidDataException($"{file.Name} in the engine package is bigger than expected.");
                        }

                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                }

                if (length != file.Length || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{file.Name} in the engine package didn't match its fingerprint.");
                }

                File.Move(temp, destination, overwrite: true);
                written++;
            }
            finally
            {
                TryDelete(temp);
            }
        }

        return written;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
