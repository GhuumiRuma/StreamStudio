using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace StreamStudio.Core.Relay;

internal enum SecureConnectionOutcome
{
    /// <summary>Windows trusts the server's certificate for that server.</summary>
    Ok,

    /// <summary>The server answered, but Windows doesn't trust its certificate for that server: nothing may be sent.</summary>
    CertificateRejected,

    /// <summary>The check couldn't finish (no answer in time, or no secure server there). FFmpeg still checks for itself.</summary>
    Unreachable,
}

/// <param name="ClockLooksWrong">The certificate isn't valid at this PC's date and time, which is usually a wrong clock.</param>
/// <param name="Detail">What went wrong, for "Copy details" (never contains a stream key).</param>
internal sealed record SecureConnectionResult(SecureConnectionOutcome Outcome, bool ClockLooksWrong = false, string? Detail = null);

/// <summary>
/// Asks Windows whether a platform's secure server can be trusted, right before the relay's FFmpeg connects to it. It
/// only opens a secure connection and closes it (it sends no stream and no key), so Stream Studio can explain a problem
/// in plain words, and Windows fetches a root certificate it doesn't have yet. It doesn't replace FFmpeg's own check.
/// </summary>
internal interface ISecureConnectionCheck
{
    Task<SecureConnectionResult> CheckAsync(string host, int port, CancellationToken cancellationToken);
}

internal sealed class WindowsSecureConnectionCheck : ISecureConnectionCheck
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);
    private readonly X509Certificate2Collection? _roots;
    private readonly TimeSpan _timeout;

    public WindowsSecureConnectionCheck()
        : this(null, DefaultTimeout)
    {
    }

    /// <summary>For tests: trusts only <paramref name="roots"/> (never Windows' stores) and downloads nothing.</summary>
    internal WindowsSecureConnectionCheck(X509Certificate2Collection? roots, TimeSpan timeout)
    {
        _roots = roots;
        _timeout = timeout;
    }

    public async Task<SecureConnectionResult> CheckAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            return new SecureConnectionResult(SecureConnectionOutcome.Unreachable, Detail: ex.SocketErrorCode.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SecureConnectionResult(SecureConnectionOutcome.Unreachable, Detail: "No answer in time.");
        }

        var errors = SslPolicyErrors.None;
        var chainProblems = X509ChainStatusFlags.NoError;
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = host,
            // Like FFmpeg: no revocation lookups, which could stall or fail on their own.
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, _, chain, policyErrors) =>
            {
                errors = policyErrors;
                if (chain is not null)
                {
                    foreach (var status in chain.ChainStatus) chainProblems |= status.Status;
                }

                return policyErrors == SslPolicyErrors.None;
            },
        };
        if (_roots is not null)
        {
            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
            policy.CustomTrustStore.AddRange(_roots);
            options.CertificateChainPolicy = policy;
        }

        var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        await using (tls.ConfigureAwait(false))
        {
            try
            {
                await tls.AuthenticateAsClientAsync(options, timeout.Token).ConfigureAwait(false);
                return new SecureConnectionResult(SecureConnectionOutcome.Ok);
            }
            catch (AuthenticationException) when (errors != SslPolicyErrors.None)
            {
                var detail = chainProblems == X509ChainStatusFlags.NoError ? errors.ToString() : $"{errors} ({chainProblems})";
                return new SecureConnectionResult(SecureConnectionOutcome.CertificateRejected, chainProblems.HasFlag(X509ChainStatusFlags.NotTimeValid), detail);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException)
            {
                return new SecureConnectionResult(SecureConnectionOutcome.Unreachable, Detail: ex.Message);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new SecureConnectionResult(SecureConnectionOutcome.Unreachable, Detail: "No answer in time.");
            }
        }
    }
}
