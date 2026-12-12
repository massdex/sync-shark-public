using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SyncShark.Dropbox;

/// <summary>Verifies the platform grant and Dropbox account before admitting the connection. One bounded attempt
/// covers authorization, token exchange and the account read.</summary>
public sealed class SignIn
{
    /// <summary>Completes platform authorization and exchange; scopes are the grant, not the requested scopes.</summary>
    public interface IAuthorizer
    {
        Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct);
    }

    private readonly CredentialStore credentials;
    private readonly IAuthorizer authorizer;
    public SignIn(CredentialStore credentials, IAuthorizer authorizer) =>
        (this.credentials, this.authorizer) = (credentials, authorizer);

    /// <summary>The registered Dropbox application key.</summary>
    public const string ClientId = "fxzcfcfkv6f7gt6";

    private const string OAuthScope = "offline";

#if WINDOWS
    // Fixed registered redirect, including port: 0.3.95 DropboxProvider.RegisteredRedirectUri (08a9d06b2).
    private const string RegisteredCallback = "http://127.0.0.1:47821/oauth/dropbox/callback/";

    /// <summary>Every coordinator uses the same registered loopback callback.</summary>
    public static Uri RedirectUri { get; } = new(RegisteredCallback);
#endif

    /// <summary>The full-account permission envelope the registered application requests and requires.</summary>
    public static readonly IReadOnlyList<string> RequiredScopes =
    [
        "account_info.read",
        "files.content.read",
        "files.content.write",
        "files.metadata.read",
        "files.metadata.write",
        "sharing.read",
        "sharing.write"
    ];

    // 0.3.95's default bound on one whole authorization attempt (DropboxOAuth.RunOperations).
    private static readonly TimeSpan AuthorizationBound = new(0, 5, 0);

    // One authorization flow at a time: never queue an invisible second browser flow behind an abandoned first one.
    private static readonly SemaphoreSlim AuthorizationGate = new(1, 1);

    /// <summary>Connects using the configured authorizer and saves the verified grant.</summary>
    public Task<(string ConnectionId, string AccountId, string RootNamespaceId, string HomeNamespaceId)>
        ConnectAccountAsync(DropboxApi api, CancellationToken ct)
    {
        return PrepareAccountAsync(api,ct,(id, account, root, home, _, refresh, _) => {
            credentials.Save(id, refresh); return Task.FromResult((id,account,root,home));
        });
    }

    /// <summary>Verify a single browser grant, then admit it in the caller's mutation boundary.</summary>
    public Task<T> PrepareAccountAsync<T>(DropboxApi api, CancellationToken ct,
        Func<string,string,string,string,string?,string,CancellationToken,Task<T>> admit)
    {
        ArgumentNullException.ThrowIfNull(api, nameof(api));
        return RunAuthorizationAttemptAsync(ct, AuthorizationBound, async attempt =>
        {
            var token = await authorizer.AuthorizeAsync(api, attempt);
            if (string.IsNullOrWhiteSpace(token.RefreshToken))
                throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
            if (!GrantAccepted(token.Scopes)) throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
            var account = await DropboxAccount.ReadAsync(api.SendAsync, token.AccessToken, attempt);
            if (token.AccountId is not null && !string.Equals(token.AccountId, account.AccountId, StringComparison.Ordinal))
                throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
            var connectionId = Connections.CreateConnectionId(account.AccountId);
            return await admit(connectionId,account.AccountId,account.RootNamespaceId,account.HomeNamespaceId,account.DisplayName,token.RefreshToken,attempt);
        });
    }

    /// <summary>Runs one authorization flow under the one-flow gate and the predecessor's bound. The bound covers the
    /// whole attempt (receipt, exchange and account read); an expired bound ends it with a retryable timeout and frees
    /// the gate for the next attempt.</summary>
    public static async Task<T> RunAuthorizationAttemptAsync<T>(CancellationToken ct, TimeSpan bound,
        Func<CancellationToken, Task<T>> attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt, nameof(attempt));
        if (!await AuthorizationGate.WaitAsync(TimeSpan.Zero, ct)) throw new InvalidOperationException(Text.Get(TextKey.SignInReturnRetry));
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(bound);
            try { return await attempt(bounded.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(Text.Get(TextKey.SignInReturnRetry));
            }
        }
        finally { AuthorizationGate.Release(); }
    }

    /// <summary>An access-token delegate for one connection, for the composition root to pass to <see cref="DropboxApi"/>.
    /// The named type stays inside this module, so the root needs only the allowed SignIn name.</summary>
    public static Func<CancellationToken, ValueTask<string?>> AccessTokenSource(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CredentialStore credentials, string connectionId, string accountId, string rootNamespaceId,
        string homeNamespaceId) =>
        new RefreshingAccessTokenSource(send, credentials, connectionId, accountId, rootNamespaceId, homeNamespaceId).GetAccessTokenAsync;

    /// <summary>Uses the retained authorization for refresh, verification and its configured refresh margin.</summary>
    public static Func<CancellationToken, ValueTask<string?>> AccessTokenSource(DropboxApi scope,
        CredentialStore credentials, string connectionId, string accountId, string rootNamespaceId, string homeNamespaceId) =>
        new RefreshingAccessTokenSource(scope.SendAsync, credentials, connectionId, accountId, rootNamespaceId, homeNamespaceId, scope.Settings.TokenRefreshMarginMinutes).GetAccessTokenAsync;

    /// <summary>A fresh S256 PKCE verifier and challenge plus an unguessable state.</summary>
    public static (string Verifier, string Challenge, string State) CreatePkceFlow()
    {
        // RFC 7636 sections 4.1 and 7.1 recommend 32 random octets for PKCE. State gets a separate draw.
        static string NewNonce() => Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = NewNonce();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge, NewNonce());
    }

    /// <summary>The authorization page URL for one flow from the approved endpoint data, requesting offline access.</summary>
    public static Uri BuildAuthorizationUri(string clientId, Uri redirectUri, string challenge, string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId, nameof(clientId));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["token_access_type"] = OAuthScope,
            ["scope"] = string.Join(' ', RequiredScopes)
        };
        return new Uri(Routes.Endpoint(DropboxProtocol.AuthorizationPath).AbsoluteUri + "?" +
                       string.Join('&', query.Select(item => Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value))));
    }

    /// <summary>The grant's scopes must be exactly the registered envelope (order-insensitive) before any credential is saved.</summary>
    public static bool GrantAccepted(IEnumerable<string> granted)
    {
        ArgumentNullException.ThrowIfNull(granted, nameof(granted));
        return granted.Where(scope => !string.IsNullOrWhiteSpace(scope)).ToHashSet(StringComparer.Ordinal)
            .SetEquals(RequiredScopes);
    }

    /// <summary>Opens a retained connection by id and returns the account namespaces it actually holds; a credential that
    /// does not derive the requested connection id is refused. A missing credential reports the reconnect action.</summary>
    public static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId)> VerifyAccountAsync(
        Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send, CredentialStore credentials, string connectionId, CancellationToken ct, bool observing = false, Action<string>? rememberName = null)
    {
        var account = await OpenRetainedAsync(send, credentials, connectionId, ct, observing);
        if (account.DisplayName is {} name) rememberName?.Invoke(name);
        return (account.AccountId, account.RootNamespaceId, account.HomeNamespaceId);
    }

    /// <summary>Reads list-only facts for the verified connection without retaining quota or plan.</summary>
    public static async Task<(string? DisplayName, string? AccountType, ulong? Used, ulong? Total)> AccountFactsAsync(
        DropboxApi scope, ILog log, CredentialStore credentials, string connectionId, CancellationToken ct)
    {
        var account = await OpenRetainedAsync(scope.SendAsync, credentials, connectionId, ct, observing: true);
        try
        {
            var bearer = scope.WithBearer(_ => ValueTask.FromResult<string?>(account.AccessToken), string.Empty);
            var space = await bearer.CallJsonAsync(DropboxProtocol.GetSpaceUsage, "null", DropboxAccount.Space, ct);
            return (account.DisplayName, account.AccountType, space.Used, space.Total);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
        {
            log.Line(e.GetType().Name);
            return (account.DisplayName, account.AccountType, null, null);
        }
    }

    /// <summary>Refreshes a supplied credential and reads its account identity; a revoked refresh token is unavailable.</summary>
    public static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId)> OpenIdentityAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string connectionId, string refreshToken, CancellationToken ct)
    {
        var opened = await OpenVerifiedAsync(send, connectionId, refreshToken, ct);
        return (opened.AccountId, opened.RootNamespaceId, opened.HomeNamespaceId);
    }

    internal static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId,
            string AccessToken, DateTime ExpiresUtc,string? DisplayName, string? AccountType)> OpenVerifiedAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string connectionId, string refreshToken, CancellationToken ct)
    {
        _ = CredentialStore.AccountTarget(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken, nameof(refreshToken));
        var token = await SignInTokens.TokenAsync(send, new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["scope"] = string.Join(' ', RequiredScopes)
        }, connectionId, ct);
        var account = await DropboxAccount.ReadAsync(send, token.AccessToken, ct);
        // The predecessor rejected a token response naming a different account before trusting the account read.
        if (token.AccountId is not null && !string.Equals(token.AccountId, account.AccountId, StringComparison.Ordinal))
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid),
                string.IsNullOrWhiteSpace(token.AccountId) ? null : new DropboxIdentityRejectedException(TextKey.RootDropboxIdentityInvalid));
        return (account.AccountId, account.RootNamespaceId, account.HomeNamespaceId, token.AccessToken, token.ExpiresUtc, account.DisplayName, account.AccountType);
    }

    /// <summary>Disconnect: removes the connection's own credential, and the fixed legacy credential only once it is
    /// proven (by the account it opens) to belong to this connection. The host/composition owner must call this for a
    /// disconnect. When the legacy owner cannot be reached (offline or an unproven ownership), the local disconnect still
    /// completes and the fixed entry is left in place (R41); a revoked token is removed as unusable; caller cancellation
    /// and native-store failures are not swallowed.</summary>
    public static Task DisconnectAsync(
        Func<string, CancellationToken, Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId)>> verify,
        CredentialStore credentials, string connectionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(verify, nameof(verify));
        ArgumentNullException.ThrowIfNull(credentials, nameof(credentials));
        return PrepareDisconnect(verify,credentials,connectionId)(ct);
    }

    /// <summary>Capture just the credentials present at membership removal; verify and remove them later.</summary>
    public static Func<CancellationToken,Task> PrepareDisconnect(
        Func<string,CancellationToken,Task<(string AccountId,string RootNamespaceId,string HomeNamespaceId)>> verify,
        CredentialStore credentials,string connectionId)
    {
        var target = CredentialStore.AccountTarget(connectionId);
        var observed = credentials.Observe(target); var captured = credentials.Observe(CredentialStore.RegisteredTarget);
        return async ct => {
            if (observed is { } entry) credentials.RemoveObserved(target, entry);
            if (captured is not { } legacy) return;
            try
            {
                var account = await verify(legacy.Value, ct);
                if (Connections.CreateConnectionId(account.AccountId) == connectionId) credentials.RemoveObserved(CredentialStore.RegisteredTarget, legacy);
            }
            catch (DropboxCredentialUnavailableException)
            {
                // A revoked token cannot be used again; it belongs to no live account and is removed.
                credentials.RemoveObserved(CredentialStore.RegisteredTarget, legacy);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The caller cancelled the disconnect; it is never swallowed.
                throw;
            }
            catch (Exception error) when (error is OperationCanceledException or TimeoutException or
                InvalidDataException or HttpRequestException or IOException or SocketException)
            {
                // Offline or unproven ownership (including an HTTP timeout or an interrupted response body):
                // the local disconnect completes and the fixed entry is left in place (R41).
            }
        };
    }

    /// <summary>Opens the retained connection or reports that it needs sign-in, without changing credential custody.</summary>
    internal static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId,
            string AccessToken, DateTime ExpiresUtc,string? DisplayName, string? AccountType)> OpenRetainedAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, CredentialStore credentials, string connectionId, CancellationToken ct, bool observing = false)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var refresh = credentials.Read(connectionId, out var fromLegacy);
        if (!string.IsNullOrWhiteSpace(refresh))
        {
            try
            {
                var account = await OpenVerifiedAsync(send, connectionId, refresh, ct);
                if (Connections.CreateConnectionId(account.AccountId) == connectionId) return account;
                if (!fromLegacy) throw new DropboxIdentityRejectedException(TextKey.RootDropboxScopeChanged);
            }
            catch (DropboxCredentialUnavailableException) { /* Revoked access also needs sign-in. */ }
        }
        if (observing) throw new DropboxCredentialUnavailableException(connectionId);
        throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
