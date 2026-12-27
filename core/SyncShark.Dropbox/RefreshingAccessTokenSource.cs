namespace SyncShark.Dropbox;

/// <summary>Refreshes and caches one connection's access token from its stored refresh token, and
/// verifies on every refresh that the authorization still belongs to the requested connection,
/// account and namespaces. <see cref="SignIn"/> builds it and <see cref="DropboxApi"/> uses both
/// operations.</summary>
public sealed class RefreshingAccessTokenSource
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
    private readonly CredentialStore _credentials;
    private readonly string _connectionId;
    private readonly (string AccountId, string RootNamespaceId, string HomeNamespaceId) _expected;
    internal string HomeNamespaceId => _expected.HomeNamespaceId;
    private readonly TimeSpan refreshMargin;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _refreshAtUtc;

    internal RefreshingAccessTokenSource(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CredentialStore credentials, string connectionId, string accountId, string rootNamespaceId,
        string homeNamespaceId, int refreshMarginMinutes, TimeProvider clock)
    {
        (refreshMargin, this.clock) = (TimeSpan.FromMinutes(refreshMarginMinutes), clock);
        ArgumentNullException.ThrowIfNull(send, nameof(send));
        ArgumentNullException.ThrowIfNull(credentials, nameof(credentials));
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
        ArgumentException.ThrowIfNullOrWhiteSpace(rootNamespaceId, nameof(rootNamespaceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(homeNamespaceId, nameof(homeNamespaceId));
        _ = CredentialStore.AccountTarget(connectionId);
        (_send, _credentials, _connectionId) = (send, credentials, connectionId);
        _expected = (accountId, rootNamespaceId, homeNamespaceId);
    }

    /// <summary>Drops the token Dropbox has rejected, unless a newer one has already replaced
    /// it.</summary>
    internal async Task ExpireAsync(string rejected, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (string.Equals(_accessToken, rejected, StringComparison.Ordinal))
                _accessToken = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A valid access token for this connection, refreshed and re-verified only when the
    /// cached one nears expiry. It throws when signed out.</summary>
    public async ValueTask<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_accessToken is not null && clock.GetUtcNow() < _refreshAtUtc)
                return _accessToken;
            // The token is the first reply; the account read that follows uses some of its life.
            DateTimeOffset? received = null;
            var account = await RetainedAccount.OpenAsync(async (request, token) =>
            {
                var reply = await _send(request, token);
                received ??= clock.GetUtcNow();
                return reply;
            }, _credentials, _connectionId, ct, observing: true);
            if (!string.Equals(account.AccountId, _expected.AccountId, StringComparison.Ordinal))
                throw new InvalidOperationException(Text.Get(TextKey.RootDropboxScopeChanged));
            if (!string.Equals(account.RootNamespaceId, _expected.RootNamespaceId,
                    StringComparison.Ordinal) ||
                !string.Equals(account.HomeNamespaceId, _expected.HomeNamespaceId,
                    StringComparison.Ordinal))
                throw DropboxErrors.AccountMoved;
            _accessToken = account.AccessToken;
            _refreshAtUtc = received!.Value + account.Lifetime - refreshMargin;
            return _accessToken;
        }
        finally
        {
            _gate.Release();
        }
    }
}
