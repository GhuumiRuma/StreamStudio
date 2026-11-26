using System.Security.Cryptography;

namespace StreamStudio.Core.Common;

/// <summary>SHA-256 fingerprints of files, written as lowercase hex.</summary>
internal static class FileHash
{
    /// <summary>Reads the file in 128 KB pieces without blocking a thread. Others may read it meanwhile.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reads the file on this thread. Others may read it, or delete it, meanwhile.</summary>
    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
