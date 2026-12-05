using Microsoft.Identity.Client;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>Microsoft sign-in for the library, in the person's own browser. The sign-in is kept in memory only: it is gone
/// when the app closes, and it is never written to disk, logged, or given to the editor.</summary>
public sealed class MsalCloudSignIn(ICloudAccountStore accounts) : ICloudTokenProvider, ICloudSignIn, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPublicClientApplication? _app;
    private string? _appKey;

    public string? SignedInAs { get; private set; }

    public event EventHandler? Changed;

    public async Task SignInAsync(CancellationToken cancellationToken) => _ = await GetTokenAsync(cancellationToken);

    public async Task<string?> GetTokenQuietlyAsync(CancellationToken cancellationToken)
    {
        var (app, scopes) = Prepare();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if ((await app.GetAccountsAsync()).FirstOrDefault() is not { } account) return null;
            return Remember(await app.AcquireTokenSilent(scopes, account).ExecuteAsync(cancellationToken));
        }
        catch (MsalUiRequiredException)
        {
            // Needs the person to sign in again. This never shows that by itself.
            return null;
        }
        catch (MsalServiceException)
        {
            throw new CloudLibraryException(CloudProblemKind.Unavailable, "Your library can't be reached right now.");
        }
        catch (MsalException)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        var (app, scopes) = Prepare();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var account = (await app.GetAccountsAsync()).FirstOrDefault();
            if (account is not null)
            {
                try
                {
                    return Remember(await app.AcquireTokenSilent(scopes, account).ExecuteAsync(cancellationToken));
                }
                catch (MsalUiRequiredException)
                {
                    // Falls through to a visible sign-in below.
                }
            }

            return Remember(await SignInCoreAsync(app, scopes, cancellationToken));
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new CloudLibraryException(CloudProblemKind.SignInRequired, "Sign-in was cancelled.");
        }
        catch (MsalException)
        {
            throw new CloudLibraryException(CloudProblemKind.SignInRequired, "Signing in didn't work. Try again.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SignOutAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_app is not null)
                foreach (var account in await _app.GetAccountsAsync()) await _app.RemoveAsync(account);
            SignedInAs = null;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _gate.Dispose();

    private static Task<AuthenticationResult> SignInCoreAsync(IPublicClientApplication app, string[] scopes, CancellationToken cancellationToken) =>
        app.AcquireTokenInteractive(scopes).WithPrompt(Prompt.SelectAccount).ExecuteAsync(cancellationToken);

    private (IPublicClientApplication App, string[] Scopes) Prepare()
    {
        var account = accounts.Current;
        if (!account.IsComplete)
            throw new CloudLibraryException(CloudProblemKind.SignInRequired, "Set up your cloud library first.");

        var key = account.TenantId + "|" + account.ClientId;
        if (_app is null || _appKey != key)
        {
            _app = PublicClientApplicationBuilder.Create(account.ClientId)
                .WithAuthority($"https://login.microsoftonline.com/{account.TenantId}")
                .WithRedirectUri("http://localhost")
                .Build();
            _appKey = key;
            SignedInAs = null;
        }

        return (_app, [$"api://{account.ClientId}/Library.ReadWrite"]);
    }

    private string Remember(AuthenticationResult result)
    {
        var name = result.Account?.Username;
        if (name != SignedInAs)
        {
            SignedInAs = name;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return result.AccessToken;
    }
}
