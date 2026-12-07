using Azure.Core;
using Microsoft.Identity.Client;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.App;

public sealed class MsalStorageSignIn : TokenCredential, IDisposable
{
    private static readonly string[] StorageScopes = ["https://storage.azure.com/.default"];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPublicClientApplication? _application;
    private StorageConnection? _connection;
    private AuthenticationResult? _lastResult;
    private string? _tokenCacheKey;

    public string? SignedInAs => _lastResult?.Account?.Username;

    public event EventHandler? Changed;

    public async Task<bool> TrySignInQuietlyAsync(StorageConnection connection, CancellationToken cancellationToken)
    {
        var application = Prepare(connection);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var account = (await application.GetAccountsAsync()).FirstOrDefault();
            if (account is null) return false;
            Remember(await application.AcquireTokenSilent(StorageScopes, account).ExecuteAsync(cancellationToken));
            return true;
        }
        catch (MsalUiRequiredException)
        {
            _lastResult = null;
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }
        catch (MsalServiceException exception)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "Microsoft sign-in is unavailable right now. Try again.", exception);
        }
        catch (MsalException exception)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "This account couldn't sign in silently. Sign in again.", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SignInAsync(StorageConnection connection, CancellationToken cancellationToken)
    {
        var application = Prepare(connection);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var account = (await application.GetAccountsAsync()).FirstOrDefault();
            if (account is not null)
            {
                try
                {
                    Remember(await application.AcquireTokenSilent(StorageScopes, account).ExecuteAsync(cancellationToken));
                    return;
                }
                catch (MsalUiRequiredException)
                {
                }
            }

            Remember(await application
                .AcquireTokenInteractive(StorageScopes)
                .WithPrompt(Prompt.SelectAccount)
                .WithUseEmbeddedWebView(false)
                .ExecuteAsync(cancellationToken));
        }
        catch (MsalClientException exception) when (exception.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new OperationCanceledException("Microsoft sign-in was canceled.", exception, cancellationToken);
        }
        catch (MsalServiceException exception)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "Microsoft sign-in is unavailable right now. Try again.", exception);
        }
        catch (MsalException exception)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "Microsoft sign-in didn't finish. Check the app registration and try again.", exception);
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
            if (_application is not null)
                foreach (var account in await _application.GetAccountsAsync())
                    await _application.RemoveAsync(account);

            _lastResult = null;
            _application = null;
            _connection = null;
            if (_tokenCacheKey is not null)
                SecureStorage.Default.Remove(_tokenCacheKey);
            _tokenCacheKey = null;
        }
        catch (MsalServiceException exception)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "Microsoft couldn't complete sign-out. Try again.", exception);
        }
        catch (MsalException exception)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "Microsoft sign-out didn't finish. Try again.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "The saved Microsoft sign-in couldn't be removed securely.", exception);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<AccessToken> GetTokenAsync(
        TokenRequestContext requestContext,
        CancellationToken cancellationToken)
    {
        var application = _application
            ?? throw new StorageBuddyException(StorageProblem.AccessDenied, "Sign in with Microsoft before opening storage.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var account = (await application.GetAccountsAsync()).FirstOrDefault()
                ?? throw new StorageBuddyException(StorageProblem.AccessDenied, "Sign in with Microsoft before opening storage.");
            var scopes = requestContext.Scopes.Length == 0 ? StorageScopes : requestContext.Scopes;
            var result = await application.AcquireTokenSilent(scopes, account).ExecuteAsync(cancellationToken);
            Remember(result);
            return new AccessToken(result.AccessToken, result.ExpiresOn);
        }
        catch (MsalUiRequiredException exception)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "Your Microsoft sign-in expired. Sign in again.", exception);
        }
        catch (MsalServiceException exception)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "Microsoft sign-in is unavailable right now. Try again.", exception);
        }
        catch (MsalException exception)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "Microsoft sign-in couldn't refresh. Sign in again.", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private IPublicClientApplication Prepare(StorageConnection connection)
    {
        if (_application is not null && connection.Normalize() == _connection)
            return _application;

        var normalized = connection.Normalize();
        if (StorageConnection.Problem(normalized) is { } problem)
            throw new StorageBuddyException(StorageProblem.Invalid, problem);

        var builder = PublicClientApplicationBuilder
            .Create(normalized.ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{normalized.TenantId}");
#if ANDROID
        builder = builder
            .WithRedirectUri("storagebuddy://auth")
            .WithParentActivityOrWindow(() => Platform.CurrentActivity);
#else
        builder = builder.WithRedirectUri("http://localhost");
#endif
        _application = builder.Build();
        _tokenCacheKey = $"storagebuddy.tokens.v1.{normalized.TenantId}.{normalized.ClientId}";
        _application.UserTokenCache.SetBeforeAccessAsync(BeforeCacheAccessAsync);
        _application.UserTokenCache.SetAfterAccessAsync(AfterCacheAccessAsync);
        _connection = normalized;
        _lastResult = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return _application;
    }

    private void Remember(AuthenticationResult result)
    {
        var changed = _lastResult?.Account?.Username != result.Account?.Username;
        _lastResult = result;
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task BeforeCacheAccessAsync(TokenCacheNotificationArgs args)
    {
        if (_tokenCacheKey is null) return;
        string? encoded;
        try
        {
            encoded = await SecureStorage.Default.GetAsync(_tokenCacheKey);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "The saved Microsoft sign-in couldn't be opened securely.", exception);
        }

        if (string.IsNullOrWhiteSpace(encoded)) return;
        try
        {
            args.TokenCache.DeserializeMsalV3(Convert.FromBase64String(encoded), shouldClearExistingCache: true);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or MsalException)
        {
            throw new StorageBuddyException(StorageProblem.AccessDenied, "The saved Microsoft sign-in is damaged. Remove this connection and sign in again.", exception);
        }
    }

    private async Task AfterCacheAccessAsync(TokenCacheNotificationArgs args)
    {
        if (_tokenCacheKey is null || !args.HasStateChanged) return;
        try
        {
            await SecureStorage.Default.SetAsync(
                _tokenCacheKey,
                Convert.ToBase64String(args.TokenCache.SerializeMsalV3()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "Microsoft sign-in couldn't be saved securely on this device.", exception);
        }
    }
}
