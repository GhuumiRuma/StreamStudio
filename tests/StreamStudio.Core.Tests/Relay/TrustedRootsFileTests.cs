using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// FFmpeg's list of trusted certificate authorities. Only made-up certificates are used, except the Refresh tests that
/// don't make up their own list, which read (never change) Windows' own lists.
/// </summary>
public sealed class TrustedRootsFileTests
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuthentication = "1.3.6.1.5.5.7.3.2";
    private const string AnyUse = "2.5.29.37.0";
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public void Select_KeepsEachUsableRootOnceInThumbprintOrder()
    {
        using var first = Authority("CN=Stream Studio Test Root A");
        using var second = Authority("CN=Stream Studio Test Root B");
        using var third = Authority("CN=Stream Studio Test Root C");
        using var firstAgain = X509CertificateLoader.LoadCertificate(first.RawData);

        var chosen = WindowsTrustedRootsFile.Select([third, first, second, firstAgain], new HashSet<string>(), Now, _ => true);

        Assert.Equal(3, chosen.Count);
        var thumbprints = chosen.Select(ThumbprintOf).ToArray();
        Assert.Equal(thumbprints.Order(StringComparer.Ordinal), thumbprints);
        Assert.Equal(
            new[] { first, second, third }.Select(WindowsTrustedRootsFile.Thumbprint).Order(StringComparer.Ordinal),
            thumbprints);
    }

    [Fact]
    public void Select_LeavesOutRootsWindowsDistrusts()
    {
        using var trusted = Authority("CN=Stream Studio Test Trusted");
        using var distrusted = Authority("CN=Stream Studio Test Distrusted");

        var chosen = WindowsTrustedRootsFile.Select(
            [trusted, distrusted], new HashSet<string> { WindowsTrustedRootsFile.Thumbprint(distrusted) }, Now, _ => true);

        Assert.Equal([WindowsTrustedRootsFile.Thumbprint(trusted)], chosen.Select(ThumbprintOf));
    }

    [Fact]
    public void Select_LeavesOutExpiredRoots()
    {
        using var current = Authority("CN=Stream Studio Test Current");
        using var expired = Authority("CN=Stream Studio Test Expired", notBefore: Now.AddYears(-2), notAfter: Now.AddDays(-1));

        var chosen = WindowsTrustedRootsFile.Select([current, expired], new HashSet<string>(), Now, _ => true);

        Assert.Equal([WindowsTrustedRootsFile.Thumbprint(current)], chosen.Select(ThumbprintOf));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(ServerAuthentication, true)]
    [InlineData(AnyUse, true)]
    [InlineData(ClientAuthentication, false)]
    public void Select_KeepsOnlyRootsAllowedForWebsites(string? use, bool kept)
    {
        using var root = Authority("CN=Stream Studio Test Uses", uses: use is null ? null : [use]);

        var chosen = WindowsTrustedRootsFile.Select([root], new HashSet<string>(), Now, _ => true);

        Assert.Equal(kept ? 1 : 0, chosen.Count);
    }

    [Fact]
    public void Select_KeepsARootThatListsWebsitesAmongOtherUses()
    {
        using var root = Authority("CN=Stream Studio Test Many Uses", uses: [ClientAuthentication, ServerAuthentication]);

        Assert.Single(WindowsTrustedRootsFile.Select([root], new HashSet<string>(), Now, _ => true));
    }

    [Fact]
    public void Select_LeavesOutRootsTheStoreDoesNotAllowForWebsites()
    {
        using var allowed = Authority("CN=Stream Studio Test Store Allowed");
        using var limited = Authority("CN=Stream Studio Test Store Limited");
        var limitedThumbprint = WindowsTrustedRootsFile.Thumbprint(limited);

        var chosen = WindowsTrustedRootsFile.Select(
            [allowed, limited], new HashSet<string>(), Now, c => WindowsTrustedRootsFile.Thumbprint(c) != limitedThumbprint);

        Assert.Equal([WindowsTrustedRootsFile.Thumbprint(allowed)], chosen.Select(ThumbprintOf));
    }

    [Fact]
    public void ToPem_WritesCertificatesFFmpegCanReadBack()
    {
        using var first = Authority("CN=Stream Studio Test Pem A");
        using var second = Authority("CN=Stream Studio Test Pem B");

        var text = WindowsTrustedRootsFile.ToPem([first.RawData, second.RawData]);

        Assert.True(Ascii.IsValid(text));
        Assert.Equal(2, CountOccurrences(text, "-----BEGIN CERTIFICATE-----"));
        var read = new X509Certificate2Collection();
        read.ImportFromPem(text);
        Assert.Equal([first.RawData, second.RawData], read.Select(c => c.RawData));
        foreach (var certificate in read) certificate.Dispose();
    }

    [Fact]
    public void ToPem_WritesNothingForNoCertificates() => Assert.Equal(string.Empty, WindowsTrustedRootsFile.ToPem([]));

    [Fact]
    public void Refresh_WorksInAFolderWithOtherCharacters_AndFFmpegIsGivenOnlyTheName()
    {
        var root = TestFolder("ss-trusted-roots-é-");
        var paths = AppPaths.ForRoot(root);
        var logger = new ListLogger<WindowsTrustedRootsFile>();
        var file = new WindowsTrustedRootsFile(paths, logger);
        try
        {
            var path = file.Refresh();

            Assert.Equal(Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName), path);
            Assert.True(File.Exists(path));
            Assert.Empty(logger.Events);
            // FFmpeg runs in that folder.
            Assert.Equal(WindowsTrustedRootsFile.FileName, FfmpegArgs.TrustedRootsArgument(path, paths.RuntimeDir));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Refresh_AnOlderListThatCantBeReplaced_IsntUsed_AndWarnsOnce()
    {
        var root = TestFolder("ss-trusted-roots-");
        var paths = AppPaths.ForRoot(root);
        var logger = new ListLogger<WindowsTrustedRootsFile>();
        var file = new WindowsTrustedRootsFile(paths, logger);
        var path = Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName);
        const string older = "an older list\n";
        try
        {
            Directory.CreateDirectory(paths.RuntimeDir);
            File.WriteAllText(path, older, Encoding.ASCII);
            // Something else has it open, and doesn't let it be replaced, while Windows' list is a different one.
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Null(file.Refresh());
                Assert.Null(file.Refresh());
            }

            Assert.Single(logger.Events);
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Equal(older, File.ReadAllText(path, Encoding.ASCII));

            // Once it can be replaced, it's Windows' current list again.
            Assert.Equal(path, file.Refresh());
            Assert.NotEqual(older, File.ReadAllText(path, Encoding.ASCII));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Refresh_WhenWindowsListsNoRoots_GivesNoList_EvenWithAnOlderOne_AndWarnsOnce()
    {
        var root = TestFolder("ss-trusted-roots-");
        var paths = AppPaths.ForRoot(root);
        var logger = new ListLogger<WindowsTrustedRootsFile>();
        var file = new WindowsTrustedRootsFile(paths, logger, _ => []);
        var path = Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName);
        try
        {
            Assert.Null(file.Refresh());
            Assert.Null(file.Refresh());
            Assert.False(File.Exists(path));

            // A list from an earlier run isn't used either: FFmpeg would trust it, or (without one) GnuTLS's own pick.
            Directory.CreateDirectory(paths.RuntimeDir);
            File.WriteAllText(path, "an older list\n", Encoding.ASCII);
            Assert.Null(file.Refresh());

            Assert.Equal(WindowsTrustedRootsFile.NoRootsProblem, Assert.Single(logger.Events));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("crypto")]
    [InlineData("io")]
    [InlineData("access")]
    public void Refresh_WhenWindowsListCantBeRead_GivesNoList_WithOrWithoutAnEarlierOne_AndWarnsOnce(string failure)
    {
        var root = TestFolder("ss-trusted-roots-");
        var paths = AppPaths.ForRoot(root);
        var logger = new ListLogger<WindowsTrustedRootsFile>();
        Exception error = failure switch
        {
            "crypto" => new CryptographicException("synthetic failure"),
            "io" => new IOException("synthetic failure"),
            _ => new UnauthorizedAccessException("synthetic failure"),
        };
        var file = new WindowsTrustedRootsFile(paths, logger, _ => throw error);
        var path = Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName);
        try
        {
            // The first time, with no list from before.
            Assert.Null(file.Refresh());
            Assert.Null(file.Refresh());
            Assert.False(File.Exists(path));

            Directory.CreateDirectory(paths.RuntimeDir);
            File.WriteAllText(path, "an older list\n", Encoding.ASCII);
            Assert.Null(file.Refresh());

            var warning = Assert.Single(logger.Events);
            Assert.StartsWith(WindowsTrustedRootsFile.NotUpdatedProblem, warning, StringComparison.Ordinal);
            Assert.EndsWith("\nsynthetic failure", warning, StringComparison.Ordinal);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Refresh_LeavesAnyOtherFailureToTheRelay_WhichThenDoesntStartFfmpeg()
    {
        var file = new WindowsTrustedRootsFile(
            AppPaths.ForRoot(TestFolder("ss-trusted-roots-")), new ListLogger<WindowsTrustedRootsFile>(), _ => throw new InvalidOperationException("synthetic failure"));

        Assert.Throws<InvalidOperationException>(() => file.Refresh());
    }

    [Fact]
    public void Refresh_AfterAProblemClears_WarnsAgainWhenItComesBack()
    {
        var root = TestFolder("ss-trusted-roots-");
        var paths = AppPaths.ForRoot(root);
        var logger = new ListLogger<WindowsTrustedRootsFile>();
        IReadOnlyList<byte[]> roots = [];
        var file = new WindowsTrustedRootsFile(paths, logger, _ => roots);
        try
        {
            Assert.Null(file.Refresh());
            roots = ["made-up root"u8.ToArray()];
            Assert.Equal(Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName), file.Refresh());
            roots = [];
            Assert.Null(file.Refresh());

            Assert.Equal(2, logger.Events.Count);
            Assert.All(logger.Events, e => Assert.Equal(WindowsTrustedRootsFile.NoRootsProblem, e));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Refresh_WritesWindowsTrustedRootsAndLeavesAnUnchangedListAlone()
    {
        var root = TestFolder("ss-trusted-roots-");
        var paths = AppPaths.ForRoot(root);
        var file = new WindowsTrustedRootsFile(paths, new ListLogger<WindowsTrustedRootsFile>());
        try
        {
            var path = file.Refresh();

            Assert.Equal(Path.Combine(paths.RuntimeDir, WindowsTrustedRootsFile.FileName), path);
            var text = File.ReadAllText(path!, Encoding.ASCII);
            var read = new X509Certificate2Collection();
            read.ImportFromPem(text);
            Assert.NotEmpty(read);
            Assert.Equal(read.Count, read.Select(WindowsTrustedRootsFile.Thumbprint).Distinct(StringComparer.Ordinal).Count());
            Assert.All(read, c => Assert.True(c.NotAfter.ToUniversalTime() >= Now.AddMinutes(-5)));
            foreach (var certificate in read) certificate.Dispose();
            Assert.False(File.Exists(path + ".tmp"));

            var written = File.GetLastWriteTimeUtc(path!);
            Assert.Equal(path, file.Refresh());
            Assert.Equal(written, File.GetLastWriteTimeUtc(path!));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static X509Certificate2 Authority(string subject, DateTime? notBefore = null, DateTime? notAfter = null, string[]? uses = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        if (uses is not null)
        {
            var oids = new OidCollection();
            foreach (var use in uses) oids.Add(new Oid(use));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: false));
        }

        return request.CreateSelfSigned(notBefore ?? Now.AddDays(-1), notAfter ?? Now.AddYears(1));
    }

    private static string ThumbprintOf(byte[] der)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(der);
        return WindowsTrustedRootsFile.Thumbprint(certificate);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string TestFolder(string prefix) => Path.Combine(AppContext.BaseDirectory, "test-runs", prefix + Guid.NewGuid().ToString("N"));
}
