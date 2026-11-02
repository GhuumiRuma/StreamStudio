using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Relay;

/// <summary>The certificate authorities the relay's FFmpeg trusts for secure connections to the platforms.</summary>
internal interface ITrustedRootsFile
{
    /// <summary>
    /// Writes the authorities Windows trusts for websites to a file FFmpeg reads, and returns its path; or null when the
    /// file doesn't hold Windows' current list, and FFmpeg isn't started (left to itself, it would trust more than
    /// Windows does). Called before each secure connection, so it follows Windows' current list, including a root
    /// Windows has just fetched.
    /// </summary>
    string? Refresh();
}

/// <summary>
/// Builds FFmpeg's list of trusted certificate authorities from Windows' own: the trusted roots of this user and of
/// this PC, without certificates Windows distrusts, expired ones, and ones Windows doesn't allow for websites.
/// FFmpeg's TLS library (GnuTLS) can read Windows' store by itself, but it then also trusts the intermediate store and
/// ignores Windows' distrusted list and usage limits, so the relay never lets it. The list is built while Stream Studio
/// runs, so it never goes stale (a list shipped with the app would, as there's no update feed).
/// </summary>
internal sealed partial class WindowsTrustedRootsFile : ITrustedRootsFile
{
    internal const string FileName = "trusted-roots.pem";
    internal const string NoRootsProblem = "Windows listed no trusted root certificates, so FFmpeg isn't started for secure connections.";
    internal const string NotUpdatedProblem = "Couldn't update FFmpeg's list of trusted certificates, so FFmpeg isn't started for secure connections.";
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    private const string AnyUse = "2.5.29.37.0";
    private const uint EnhancedKeyUsageProperty = 9; // CERT_ENHKEY_USAGE_PROP_ID
    private static readonly StoreLocation[] Locations = [StoreLocation.CurrentUser, StoreLocation.LocalMachine];
    private readonly AppPaths _paths;
    private readonly ILogger<WindowsTrustedRootsFile> _logger;
    private readonly Func<DateTime, IReadOnlyList<byte[]>> _readRoots;
    private readonly object _gate = new();
    private string? _lastProblem;

    public WindowsTrustedRootsFile(AppPaths paths, ILogger<WindowsTrustedRootsFile> logger)
        : this(paths, logger, ReadWindowsRoots)
    {
    }

    /// <summary>Reads the roots with <paramref name="readRoots"/> instead of from Windows (tests pass made-up ones).</summary>
    internal WindowsTrustedRootsFile(AppPaths paths, ILogger<WindowsTrustedRootsFile> logger, Func<DateTime, IReadOnlyList<byte[]>> readRoots)
    {
        _paths = paths;
        _logger = logger;
        _readRoots = readRoots;
    }

    public string? Refresh()
    {
        lock (_gate)
        {
            // FFmpeg runs in this folder, so a name it can't open (GnuTLS opens the file with the ANSI file functions) is
            // given to it as the bare file name: see FfmpegArgs.TrustedRootsArgument.
            var path = Path.Combine(_paths.RuntimeDir, FileName);
            var temp = path + ".tmp";
            try
            {
                var text = ToPem(_readRoots(DateTime.UtcNow));
                if (text.Length == 0) return Problem(NoRootsProblem, null);
                Directory.CreateDirectory(_paths.RuntimeDir);
                if (!File.Exists(path) || !string.Equals(File.ReadAllText(path, Encoding.ASCII), text, StringComparison.Ordinal))
                {
                    File.WriteAllText(temp, text, Encoding.ASCII);
                    File.Move(temp, path, overwrite: true);
                }

                _lastProblem = null;
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // An older list may still be there, but it isn't Windows' current one (a root Windows now distrusts, for
                // example), so it isn't used: the next try writes it again.
                TryDelete(temp);
                return Problem(NotUpdatedProblem, ex);
            }
        }
    }

    private string? Problem(string message, Exception? exception)
    {
        if (!string.Equals(_lastProblem, message, StringComparison.Ordinal))
        {
            _lastProblem = message;
            _logger.LogWarning(exception, "{Problem}", message);
        }

        return null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The DER bytes of the roots Windows trusts for websites now, in a fixed order.</summary>
    internal static IReadOnlyList<byte[]> ReadWindowsRoots(DateTime utcNow)
    {
        var distrusted = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<X509Certificate2>();
        try
        {
            foreach (var location in Locations)
            {
                foreach (var certificate in ReadStore(StoreName.Disallowed, location))
                {
                    distrusted.Add(Thumbprint(certificate));
                    certificate.Dispose();
                }

                candidates.AddRange(ReadStore(StoreName.Root, location));
                candidates.AddRange(ReadStore(StoreName.AuthRoot, location));
            }

            return Select(candidates, distrusted, utcNow, AllowedForWebsitesInStore);
        }
        finally
        {
            foreach (var certificate in candidates) certificate.Dispose();
        }
    }

    /// <summary>
    /// Which roots go in the list: each once, none that Windows distrusts, none expired, and only ones allowed for
    /// websites by the certificate itself and by <paramref name="allowedInStore"/>.
    /// </summary>
    internal static IReadOnlyList<byte[]> Select(IEnumerable<X509Certificate2> candidates, IReadOnlySet<string> distrustedThumbprints, DateTime utcNow, Func<X509Certificate2, bool> allowedInStore)
    {
        var chosen = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var certificate in candidates)
        {
            var thumbprint = Thumbprint(certificate);
            if (chosen.ContainsKey(thumbprint) || distrustedThumbprints.Contains(thumbprint)) continue;
            if (certificate.NotAfter.ToUniversalTime() < utcNow) continue;
            if (!AllowsWebsites(certificate) || !allowedInStore(certificate)) continue;
            chosen.Add(thumbprint, certificate.RawData);
        }

        return [.. chosen.Values];
    }

    internal static string ToPem(IReadOnlyList<byte[]> certificates)
    {
        var text = new StringBuilder();
        foreach (var certificate in certificates) text.Append(PemEncoding.Write("CERTIFICATE", certificate)).Append('\n');
        return text.ToString();
    }

    internal static string Thumbprint(X509Certificate2 certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    private static X509Certificate2[] ReadStore(StoreName name, StoreLocation location)
    {
        try
        {
            using var store = new X509Store(name, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certificates = store.Certificates;
            var result = new X509Certificate2[certificates.Count];
            certificates.CopyTo(result, 0);
            return result;
        }
        catch (CryptographicException)
        {
            return []; // A store this PC doesn't have.
        }
    }

    // The certificate's own list of uses, when it has one.
    private static bool AllowsWebsites(X509Certificate2 certificate)
    {
        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509EnhancedKeyUsageExtension usage && !AllowsWebsites(usage.EnhancedKeyUsages)) return false;
        }

        return true;
    }

    private static bool AllowsWebsites(OidCollection uses)
    {
        foreach (var use in uses)
        {
            if (use.Value is ServerAuthentication or AnyUse) return true;
        }

        return false;
    }

    // The uses Windows' store allows for the root (set by Microsoft's root program, or on this PC); none set means all.
    private static unsafe bool AllowedForWebsitesInStore(X509Certificate2 certificate)
    {
        byte[] data;
        try
        {
            var context = certificate.Handle;
            uint size = 0;
            if (!CertGetCertificateContextProperty(context, EnhancedKeyUsageProperty, null, ref size))
            {
                // Not set: no limit. Couldn't read: it's still a root Windows lists as trusted, and the check right before
                // each connection applies Windows' own rules anyway.
                return true;
            }

            data = new byte[size];
            fixed (byte* pointer = data)
            {
                if (!CertGetCertificateContextProperty(context, EnhancedKeyUsageProperty, pointer, ref size)) return true;
            }

            Array.Resize(ref data, (int)size);
        }
        finally
        {
            GC.KeepAlive(certificate);
        }

        try
        {
            return AllowsWebsites(new X509EnhancedKeyUsageExtension(new AsnEncodedData(data), critical: false).EnhancedKeyUsages);
        }
        catch (CryptographicException)
        {
            return false; // A limit Stream Studio can't read: leave the root out.
        }
    }

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CertGetCertificateContextProperty(IntPtr certificateContext, uint propertyId, byte* data, ref uint size);
}
