using Microsoft.Identity.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>
/// Microsoft sign-in for the library, in the person's own browser. The MSAL token cache stays in secrets.dat, encrypted for
/// the current Windows account, so silent renewal can continue after Stream Studio restarts. Tokens never go to the editor.
/// </summary>
public sealed class MsalCloudSignIn : ICloudTokenProvider, ICloudSignIn, IDisposable
{
    private readonly ICloudAccountStore _accounts;
    private readonly MsalCloudTokenCache? _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPublicClientApplication? _app;
    private string? _appKey;

    public MsalCloudSignIn(ICloudAccountStore accounts)
        : this(accounts, null, NullLogger<MsalCloudSignIn>.Instance)
    {
    }

    public MsalCloudSignIn(ICloudAccountStore accounts, ISecretStore? secrets, ILogger<MsalCloudSignIn> logger)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(logger);
        _accounts = accounts;
        if (secrets is not null) _cache = new MsalCloudTokenCache(secrets, logger);
    }

    public string? SignedInAs { get; private set; }

    public event EventHandler? Changed;

    public async Task SignInAsync(CancellationToken cancellationToken) => _ = await GetTokenAsync(cancellationToken);

    public Task<string?> GetTokenQuietlyAsync(CancellationToken cancellationToken) =>
        GetTokenQuietlyAsync(cancellationToken, forceRefresh: false);

    public async Task<string?> GetTokenQuietlyAsync(CancellationToken cancellationToken, bool forceRefresh)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var (app, scopes) = Prepare();
            if ((await app.GetAccountsAsync()).FirstOrDefault() is not { } account)
            {
                ForgetName();
                return null;
            }

            return Remember(await app.AcquireTokenSilent(scopes, account)
                .WithForceRefresh(forceRefresh)
                .ExecuteAsync(cancellationToken));
        }
        catch (MsalUiRequiredException)
        {
            ForgetName();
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

    public Task<string> GetTokenAsync(CancellationToken cancellationToken) =>
        GetTokenAsync(cancellationToken, forceRefresh: false);

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken, bool forceRefresh)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var (app, scopes) = Prepare();
            var account = (await app.GetAccountsAsync()).FirstOrDefault();
            if (account is not null)
            {
                try
                {
                    return Remember(await app.AcquireTokenSilent(scopes, account)
                        .WithForceRefresh(forceRefresh)
                        .ExecuteAsync(cancellationToken));
                }
                catch (MsalUiRequiredException)
                {
                    ForgetName();
                }
            }
            else
            {
                ForgetName();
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
        }
        finally
        {
            try
            {
                _cache?.Clear();
                _app = null;
                _appKey = null;
                SignedInAs = null;
            }
            finally
            {
                _gate.Release();
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose() => _gate.Dispose();

    private static Task<AuthenticationResult> SignInCoreAsync(IPublicClientApplication app, string[] scopes, CancellationToken cancellationToken) =>
        app.AcquireTokenInteractive(scopes).WithPrompt(Prompt.SelectAccount).ExecuteAsync(cancellationToken);

    private (IPublicClientApplication App, string[] Scopes) Prepare()
    {
        var account = _accounts.Current;
        if (!account.IsComplete)
            throw new CloudLibraryException(CloudProblemKind.SignInRequired, "Set up your cloud library first.");

        var tenantId = Guid.Parse(account.TenantId.Trim()).ToString("D");
        var clientId = Guid.Parse(account.ClientId.Trim()).ToString("D");
        var key = tenantId + "|" + clientId;
        if (_app is null || _appKey != key)
        {
            _app = PublicClientApplicationBuilder.Create(clientId)
                .WithAuthority($"https://login.microsoftonline.com/{tenantId}")
                .WithRedirectUri("http://localhost")
                .Build();
            _cache?.Attach(_app.UserTokenCache, key);
            _appKey = key;
            ForgetName();
        }

        return (_app, [$"api://{clientId}/Library.ReadWrite"]);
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

    private void ForgetName()
    {
        if (SignedInAs is null) return;
        SignedInAs = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
