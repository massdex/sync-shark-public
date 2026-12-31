using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Applies account and confirmed notice changes for the typed host API.</summary>
public sealed class Commands
{
#if WINDOWS
    private static readonly Lazy<DropboxApi> DefaultApi = new(() => {
        var settings = SettingsParser.Load();
        return new DropboxApi(DropboxHttp.CreateClient(settings), settings.Clock, settings, new DiagnosticLog());
    });
#endif
    internal DropboxApi Api { get; }
    internal CredentialStore Credentials { get; }
    internal Connections Connections { get; } = new();
    internal string ProductRoot { get; }
    internal System.Collections.Concurrent.ConcurrentDictionary<string, (string AccountId, string RootNamespaceId, string HomeNamespaceId)> Verified { get; } = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DropboxApi> linked = new(StringComparer.Ordinal);
    private DropboxApi NewScope() => Api.CreateAccountScope(new DiagnosticLog(), null, string.Empty);
    private DropboxApi Linked(string id) => linked.GetOrAdd(id, _ => NewScope());
    private readonly SignIn signIn;

#if WINDOWS
    internal GoogleAccounts Google { get; init; } = new();
    public Commands() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ResourceNames.ProductFolder), DefaultApi.Value, new CredentialStore()) { }
    internal Commands(string root, DropboxApi api, CredentialStore credentials) : this(root, api, credentials, new SignInCallback()) { }
#endif
    /// <summary>Commands over the product folder, the Dropbox client, the platform's token store and its sign-in.</summary>
    public Commands(string root, DropboxApi api, CredentialStore credentials, SignIn.IAuthorizer authorizer)
    {
        (ProductRoot, Api, Credentials) = (root, api, credentials);
        signIn = new SignIn(authorizer);
    }

    /// <summary>The Dropbox reader, writer and file actions for one connected account: the provider factory an attached <see cref="Host"/> takes.</summary>
    public async Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)> ProviderFor(string connectionId, CancellationToken ct)
    {
        if (Dropbox.Connections.IsGoogle(connectionId)) throw new InvalidDataException(Text.Get(TextKey.GoogleFoldersOnly));
        if (!Connections.Read(ProductRoot).Contains(connectionId, StringComparer.Ordinal))
            throw new DropboxCredentialUnavailableException(connectionId);
        // The host's provider factory runs once per connection, not once per pair or request.
        var authorization = Linked(connectionId);
        var token = Verified.TryGetValue(connectionId, out var known)
            ? SignIn.AccessTokenSource(authorization, Credentials, connectionId, known.AccountId, known.RootNamespaceId, known.HomeNamespaceId) :
            // Off the caller's context: a UI thread that waits for the provider could never run the verification's continuations.
            await Task.Run(() => SignIn.OpenAccessTokenSourceAsync(authorization, Credentials, connectionId, name => RememberName(connectionId,name), ct), ct).ConfigureAwait(false);
        var scope = authorization.WithBearer(token, token.RootNamespaceId);
        var provider = new DropboxProvider(scope, new Dispatcher(scope));
        return (provider, provider, provider);
    }

    internal async Task<ApiResult> Connect(Host host,CancellationToken ct) {
        try {
            var result = await Admit(host,ct);
            return result.Status == ApiResult.Partial ? Failed(result.Status,result.Value,result.Reason!,TextKey.SignInReturnRetry) : result;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) {
            // A verification refusal keeps the refused status HostApi gives InvalidDataException.
            return Failed(e is InvalidDataException ? ApiResult.Refused : ApiResult.Failed,null,RunLog.FailureTag(e),
                e is SignInFailedException failed ? failed.Cause : TextKey.SignInReturnRetry);
        }
    }

    // The add-account boundary explains its own failure: the display-safe reason key, logged once with the failure tag
    // (type, HResult and frames; never a message, payload, account id or credential).
    internal static ApiResult Failed(string status,object? value,string tag,TextKey reason) {
        var line = reason + "; " + tag;
        new DiagnosticLog().Line(line);
        return new(status,value,line,reason);
    }

    private Task<ApiResult> Admit(Host host,CancellationToken ct) => signIn.PrepareAccountAsync(NewScope(),ct,(id,account,ns,home,name,refresh,token) => host.Mutate(async () => {
        var root = ProductRoot;
        Credentials.Save(id,refresh);
        var accountId = new AccountId(id);
        try { Connections.SetConnected(ProductRoot,ref root,id,true,name); }
        catch (Exception e) when (e is not OutOfMemoryException) { return new ApiResult(ApiResult.Partial,accountId,RunLog.FailureTag(e)); }
        Verified[id] = (account,ns,home);
        host.Providers.Detach(id); // The kept provider is bound to the space the account had before.
        host.Changes.Changed();
        foreach (var pair in await host.List(CancellationToken.None)) {
            if (pair.ConnectionId != id || pair.Rules.Paused) continue;
            // A pair still running for the old space starts again, and checks its Dropbox folder first.
            var moved = pair.Roots is {} roots && roots.RemoteNamespaceId != ns && host.Progress(pair.Id) != null;
            await host.LaunchOrSwitchOff(pair, () => moved ? host.Restart(pair.Id, CancellationToken.None) : host.Launch(pair, CancellationToken.None));
        }
        return new(ApiResult.Ok,accountId);
    },token));

    private void RememberName(string id,string name) {
        try { Connections.RememberName(ProductRoot,id,name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }

    // Account reads never hold the engine's mutation gate while contacting Dropbox.
    internal async Task<ApiResult> Accounts(CancellationToken ct, string? id = null, bool drivePairs = false) {
        ct.ThrowIfCancellationRequested();
        IEnumerable<KeyValuePair<string, string?>> accounts = Connections.ReadAccounts(ProductRoot);
#if WINDOWS
        var stamps = new Dictionary<string, long?>();
#else
        accounts = accounts.Where(a => !Dropbox.Connections.IsGoogle(a.Key));
#endif
        var rows = await Task.WhenAll(accounts.Where(a => id == null || a.Key == id).Select(async a => {
#if WINDOWS
            if (Dropbox.Connections.IsGoogle(a.Key)) return await Google.Facts(this, a.Key, a.Value, stamps, ct) with { Pairs = drivePairs ? true : null };
#endif
            try {
                var facts = await SignIn.AccountFactsAsync(Linked(a.Key), new DiagnosticLog(), Credentials, a.Key, ct);
                if (a.Value == null && facts.DisplayName is {} name) RememberName(a.Key, name);
                return new AccountInfo(a.Key, a.Value ?? facts.DisplayName, facts.Used, facts.Total, facts.AccountType, DropboxProtocol.ProviderId, Verified: true);
            } catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) {
                new DiagnosticLog().Line(RunLog.FailureTag(e));
                return new AccountInfo(a.Key, a.Value, Provider: DropboxProtocol.ProviderId,
                    Verified: e.GetBaseException() is DropboxCredentialUnavailableException or DropboxIdentityRejectedException ? false : null);
            }
        }));
#if WINDOWS
        ct.ThrowIfCancellationRequested();
        if (stamps.Count != 0 && !GoogleAccounts.Current(this, stamps)) return GoogleAccounts.Stale;
#endif
        return new(ApiResult.Ok, rows);
    }

    internal async Task<ApiResult> Disconnect(Host host,AccountId account,CancellationToken ct) {
        var id = account.Id;
#if WINDOWS
        if (Dropbox.Connections.IsGoogle(id)) return await GoogleAccounts.Disconnect(this, host, id, ct);
#endif
        _ = CredentialStore.AccountTarget(id);
#if WINDOWS
        var reason = await host.Drives.DisconnectDrive(id,Revoke,ct);
#else
        var reason = await Revoke();
#endif
        return reason == null ? new(ApiResult.Ok,account) : new(ApiResult.Partial,account,reason);
        async Task<string?> Revoke() {
            Func<CancellationToken,Task>? cleanup = null;
            var detached = await host.Mutate(async () => {
                await host.DetachAccount(await host.List(ct), id);
                var authorization = Linked(id);
                cleanup = SignIn.PrepareDisconnect((legacy,token) => SignIn.OpenIdentityAsync(authorization.SendAsync,id,legacy,token),Credentials,id);
                var root = ProductRoot;
                Connections.SetConnected(ProductRoot,ref root,id,false);
                host.Providers.Detach(id); // After the removal: until then a new provider can still be opened.
                Verified.TryRemove(id,out _);
                linked.TryRemove(id,out _);
                host.Changes.Changed();
                return new(ApiResult.Ok);
            },ct);
            if (!detached.IsOk()) throw new InvalidOperationException(detached.Status);
            try {
                await cleanup!(ct);
                return null;
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return RunLog.FailureTag(e); }
        }
    }

    private static InvalidDataException Refused(string path) => new(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, path)));

    private static IContentHash HashFor(PairDef pair) =>
#if WINDOWS
        pair.Provider == PairDef.GoogleDrive ? GoogleAccounts.NewHash() :
#endif
        new ContentHash();

    internal static async Task DeleteNotice(Host host, PairDef pair, ItemRow row, string version, CancellationToken ct)
    {
        using var hash = HashFor(pair);
#if WINDOWS
        await SyncShark.Core.Act.RecycleRefusal.Delete(pair, row, version, hash, Confirmed, ct);
#else
        if (SyncShark.Core.Act.RecycleRefusal.BoundHash(pair, row, version) is not {} content) throw Refused(row.Path);
        try {
            await host.LocalFiles.DeleteVersionAsync(pair, row.Path, row.Local!, content, hash, delete => Confirmed((current, item) => {
                if (SyncShark.Core.Act.RecycleRefusal.BoundHash(current, item, version) != content || item.Local != row.Local) throw Refused(row.Path);
                delete();
            }), ct);
        }
        catch (Exception e) when (e is ChangedUnderneathException or IOException { InnerException: ChangedUnderneathException }) {
            throw new InvalidDataException(Text.Get(TextKey.FailChanged, (TextArg.Path, row.Path)), e);
        }
#endif
        async Task Confirmed(Action<PairDef, ItemRow> discard) {
            await host.Gate.WaitAsync(ct);
            try {
                if (host.Store == null || !await host.Store.Pairs.WithVisibleNoticeAsync(pair.Id, row.Path, discard, ct))
                    throw Refused(row.Path);
                Cli.Shared.LogFiles.Result(nameof(DeleteNotice),nameof(Outcome.Done),row.Path,pair.Id);
                await host.Retry(pair.Id, row.Path, ct);
            } finally { host.Gate.Release(); }
        }
    }
}
