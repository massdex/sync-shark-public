namespace SyncShark.Dropbox;

/// <summary>Opens a connection from its stored credential and verifies the account it belongs
/// to.</summary>
internal static class RetainedAccount
{
    /// <summary>Opens the retained connection or reports that it needs sign-in, without changing
    /// credential custody.</summary>
    internal static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId,
            string AccessToken, TimeSpan Lifetime, string? DisplayName,
                string? AccountType)> OpenAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
            CredentialStore credentials, string connectionId, CancellationToken ct,
            bool observing = false)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var refresh = credentials.Read(connectionId, out var fromLegacy);
        if (!string.IsNullOrWhiteSpace(refresh))
        {
            try
            {
                var account = await VerifyAsync(send, connectionId, refresh, ct);
                if (Connections.CreateConnectionId(account.AccountId) == connectionId)
                    return account;
                if (!fromLegacy)
                    throw new DropboxIdentityRejectedException(TextKey.RootDropboxScopeChanged);
            }
            catch (
                DropboxCredentialUnavailableException) { /* Revoked access also needs sign-in. */ }
        }
        if (observing)
            throw new DropboxCredentialUnavailableException(connectionId);
        throw new InvalidDataException(Text.Get(TextKey.SignInReturnRetry));
    }

    /// <summary>Exchanges a refresh token and reads the account it opens; a token naming another
    /// account is refused.</summary>
    internal static async Task<(string AccountId, string RootNamespaceId, string HomeNamespaceId,
            string AccessToken, TimeSpan Lifetime, string? DisplayName,
                string? AccountType)> VerifyAsync(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string connectionId, string refreshToken, CancellationToken ct)
    {
        _ = CredentialStore.AccountTarget(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken, nameof(refreshToken));
        var token = await SignInTokens.TokenAsync(send, new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["client_id"] = SignIn.ClientId,
            ["scope"] = string.Join(' ', SignIn.RequiredScopes)
        }, connectionId, ct);
        var account = await DropboxAccount.ReadAsync(send, token.AccessToken, ct);
        // The predecessor rejected a token response naming a different account before trusting the
        // account read.
        if (token.AccountId is not null
            && !string.Equals(token.AccountId, account.AccountId, StringComparison.Ordinal))
            throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid),
                string.IsNullOrWhiteSpace(token.AccountId) ? null
                    : new DropboxIdentityRejectedException(TextKey.RootDropboxIdentityInvalid));
        return (account.AccountId, account.RootNamespaceId, account.HomeNamespaceId,
            token.AccessToken, token.Lifetime, account.DisplayName, account.AccountType);
    }
}
