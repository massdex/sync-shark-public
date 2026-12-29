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
    // Empty when the namespaces are not yet known; the first successful open then sets it.
    private (string AccountId, string RootNamespaceId, string HomeNamespaceId)? _expected;
    /// <summary>The root namespace that every token of this source must open.</summary>
    public string RootNamespaceId => _expected!.Value.RootNamespaceId;
    internal string HomeNamespaceId => _expected!.Value.HomeNamespaceId;
    private readonly TimeSpan refreshMargin;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _refreshAtUtc;

    internal RefreshingAccessTokenSource(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CredentialStore credentials, string connectionId,
        (string AccountId, string RootNamespaceId, string HomeNamespaceId)? expected,
        int refreshMarginMinutes, TimeProvider clock)
    {
        (refreshMargin, this.clock) = (TimeSpan.FromMinutes(refreshMarginMinutes), clock);
        ArgumentNullException.ThrowIfNull(send, nameof(send));
        ArgumentNullException.ThrowIfNull(credentials, nameof(credentials));
        if (expected is var (accountId, rootNamespaceId, homeNamespaceId))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
            ArgumentException.ThrowIfNullOrWhiteSpace(rootNamespaceId, nameof(rootNamespaceId));
            ArgumentException.ThrowIfNullOrWhiteSpace(homeNamespaceId, nameof(homeNamespaceId));
        }
        _ = CredentialStore.AccountTarget(connectionId);
        (_send, _credentials, _connectionId, _expected) =
            (send, credentials, connectionId, expected);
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
    /// cached one nears expiry. It throws when signed out. A refresh gives the account's name to
    /// <paramref name="rememberName"/>.</summary>
    public async ValueTask<string> GetAccessTokenAsync(CancellationToken ct = default,
        Action<string>? rememberName = null)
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
            }, _credentials, _connectionId, ct);
            var expected = _expected ??=
                (account.AccountId, account.RootNamespaceId, account.HomeNamespaceId);
            if (!string.Equals(account.AccountId, expected.AccountId, StringComparison.Ordinal))
                throw new InvalidOperationException(Text.Get(TextKey.RootDropboxScopeChanged));
            if (!string.Equals(account.RootNamespaceId, expected.RootNamespaceId,
                    StringComparison.Ordinal) ||
                !string.Equals(account.HomeNamespaceId, expected.HomeNamespaceId,
                    StringComparison.Ordinal))
                throw DropboxErrors.AccountMoved;
            _accessToken = account.AccessToken;
            _refreshAtUtc = received!.Value + account.Lifetime - refreshMargin;
            if (account.DisplayName is { } name)
                rememberName?.Invoke(name);
            return _accessToken;
        }
        finally
        {
            _gate.Release();
        }
    }
}
