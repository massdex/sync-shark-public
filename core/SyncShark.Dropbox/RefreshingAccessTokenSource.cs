namespace SyncShark.Dropbox;

/// <summary>Refreshes and caches one connection's access token from its stored refresh token, and verifies on every
/// refresh that the authorization still belongs to the requested connection, account and namespaces. The composition
/// root passes its "send" as <see cref="DropboxApi.SendAsync(HttpRequestMessage, CancellationToken)"/> or builds the delegate with <see cref="SignIn"/>.</summary>
public sealed class RefreshingAccessTokenSource
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
    private readonly CredentialStore _credentials;
    private readonly string _connectionId;
    private readonly (string AccountId, string RootNamespaceId, string HomeNamespaceId) _expected;
    private readonly int refreshMarginMinutes;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTime _refreshAtUtc;

    /// <summary>The first-bind form, for a connection whose pair root (folder id) is not saved yet.</summary>
    public RefreshingAccessTokenSource(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CredentialStore credentials, string connectionId, string accountId, string rootNamespaceId, string homeNamespaceId)
        : this(send,credentials,connectionId,accountId,rootNamespaceId,homeNamespaceId,SettingsParser.Load().TokenRefreshMarginMinutes) { }

    internal RefreshingAccessTokenSource(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CredentialStore credentials, string connectionId, string accountId, string rootNamespaceId,
        string homeNamespaceId, int refreshMarginMinutes)
    {
        this.refreshMarginMinutes = refreshMarginMinutes;
        ArgumentNullException.ThrowIfNull(send, nameof(send));
        ArgumentNullException.ThrowIfNull(credentials, nameof(credentials));
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
        ArgumentException.ThrowIfNullOrWhiteSpace(rootNamespaceId, nameof(rootNamespaceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(homeNamespaceId, nameof(homeNamespaceId));
        _ = CredentialStore.AccountTarget(connectionId);
        (_send, _credentials, _connectionId) = (send, credentials, connectionId);
        _expected = (accountId, rootNamespaceId, homeNamespaceId);
    }

    // SignIn passes GetAccessTokenAsync directly so DropboxApi can expire the bearer rejected by this request.
    internal async Task ExpireAsync(string rejected, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { if (string.Equals(_accessToken, rejected, StringComparison.Ordinal)) _accessToken = null; }
        finally { _gate.Release(); }
    }

    /// <summary>A valid access token for this connection, refreshed and re-verified only when the cached one nears expiry.
    /// Its shape fits <see cref="DropboxApi"/>'s access-token delegate; it throws rather than returning null when signed out.</summary>
    public async ValueTask<string?> GetAccessTokenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_accessToken is not null && DateTime.UtcNow < _refreshAtUtc) return _accessToken;
            var account = await SignIn.OpenRetainedAsync(_send, _credentials, _connectionId, ct, observing: true);
            if (!string.Equals(account.AccountId, _expected.AccountId, StringComparison.Ordinal) ||
                !string.Equals(account.RootNamespaceId, _expected.RootNamespaceId, StringComparison.Ordinal) ||
                !string.Equals(account.HomeNamespaceId, _expected.HomeNamespaceId, StringComparison.Ordinal))
                throw new InvalidOperationException(Text.Get(TextKey.RootDropboxScopeChanged));
            _accessToken = account.AccessToken;
            _refreshAtUtc = account.ExpiresUtc.AddMinutes(-refreshMarginMinutes);
            return _accessToken;
        }
        finally { _gate.Release(); }
    }
}
