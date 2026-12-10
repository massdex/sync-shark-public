using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Applies account, root and confirmed notice changes for the typed host API.</summary>
public sealed class Commands
{
#if WINDOWS
    private static readonly Lazy<DropboxApi> DefaultApi = new(() => {
        var settings = SettingsParser.Load();
        return new DropboxApi(DropboxHttp.CreateClient(settings), settings.Clock, settings, new Host.DiagnosticLog());
    });
#endif
    internal DropboxApi Api { get; }
    internal CredentialStore Credentials { get; }
    internal Connections Connections { get; } = new();
    internal string ProductRoot { get; }
    internal System.Collections.Concurrent.ConcurrentDictionary<string, (string AccountId, string RootNamespaceId, string HomeNamespaceId)> Verified { get; } = new();
    private readonly SignIn signIn;

#if WINDOWS
    public Commands() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ResourceNames.ProductFolder), DefaultApi.Value, new CredentialStore()) { }
    internal Commands(string root, DropboxApi api, CredentialStore credentials) : this(root, api, credentials, new SignInCallback()) { }
#endif
    /// <summary>Commands over the product folder, the Dropbox client, the platform's token store and its sign-in.</summary>
    public Commands(string root, DropboxApi api, CredentialStore credentials, SignIn.IAuthorizer authorizer)
    {
        (ProductRoot, Api, Credentials) = (root, api, credentials);
        signIn = new SignIn(credentials, authorizer);
    }

    /// <summary>The Dropbox reader and writer for one connected account: the provider factory an attached <see cref="Host"/> takes.</summary>
    public (IRemoteReader Reader, IRemoteWriter Writer) ProviderFor(string connectionId, CancellationToken ct)
    {
        if (!Connections.Read(ProductRoot).Contains(connectionId, StringComparer.Ordinal))
            throw new DropboxCredentialUnavailableException(connectionId);
        // The host's synchronous provider factory runs once per connection, not once per pair or request.
        var identity = Verified.TryGetValue(connectionId, out var known) ? known :
            // Off the caller's context: an app's UI thread blocked here could never run the verification's continuations.
            Task.Run(() => VerifyAccount(connectionId, ct, observing: true), ct).GetAwaiter().GetResult();
        var token = SignIn.AccessTokenSource(Api.SendAsync, Credentials, connectionId,
            identity.AccountId, identity.RootNamespaceId, identity.HomeNamespaceId);
        var scope = Api.CreateAccountScope(new Host.DiagnosticLog(), token, identity.RootNamespaceId);
        var provider = new DropboxProvider(scope, new Dispatcher(scope));
        return (provider, provider);
    }

    internal Task<ApiResult> Connect(Host host,CancellationToken ct) => signIn.PrepareAccountAsync(Api,ct,async (id,account,ns,home,name,refresh,token) => {
        await host.Gate.WaitAsync(token);
        try {
            if (host.StartupState != HostInfo.Ready) throw new InvalidOperationException(host.StartupState);
            var root = ProductRoot; Credentials.Save(id,refresh);
            var accountId = new AccountId(id);
            try { Connections.SetConnected(ProductRoot,ref root,id,true,name); }
            catch (Exception e) when (e is not OutOfMemoryException) { return new ApiResult(ApiResult.Partial,accountId,RunLog.FailureTag(e)); }
            Verified[id] = (account,ns,home); host.Changed(); return new(ApiResult.Ok,accountId);
        } finally { host.Gate.Release(); }
    });

    internal Task<(string AccountId,string RootNamespaceId,string HomeNamespaceId)> VerifyAccount(string id,CancellationToken ct,bool observing=false) =>
        SignIn.VerifyAccountAsync(Api.SendAsync,Credentials,id,ct,observing,name => RememberName(id,name));

    private void RememberName(string id,string name) {
        try { Connections.RememberName(ProductRoot,id,name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { new Host.DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }

    private readonly SemaphoreSlim nameReads = new(1);

    // Account reads never hold the engine's mutation gate while contacting Dropbox.
    internal async Task<ApiResult> Accounts(CancellationToken ct, string? id = null) {
        await nameReads.WaitAsync(ct);
        try {
            var accounts = Connections.ReadAccounts(ProductRoot);
            var rows = await Task.WhenAll(accounts.Where(a => id == null || a.Key == id).Select(async a => {
                try {
                    var facts = await SignIn.AccountFactsAsync(Api, new Host.DiagnosticLog(), Credentials, a.Key, ct);
                    if (a.Value == null && facts.DisplayName is {} name) RememberName(a.Key, name);
                    return new AccountInfo(a.Key, a.Value ?? facts.DisplayName, facts.Used, facts.Total, facts.AccountType, DropboxProtocol.ProviderId, Verified: true);
                } catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) {
                    new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
                    return new AccountInfo(a.Key, a.Value, Provider: DropboxProtocol.ProviderId,
                        Verified: e.GetBaseException() is DropboxCredentialUnavailableException or DropboxIdentityRejectedException ? false : null);
                }
            }));
            return new(ApiResult.Ok, rows);
        } finally { nameReads.Release(); }
    }

    internal async Task<string?> Disconnect(Host host,string id,CancellationToken ct) {
        _ = CredentialStore.AccountTarget(id);
#if WINDOWS
        return await host.DisconnectDrive(id,Revoke,ct);
#else
        return await Revoke();
#endif
        async Task<string?> Revoke() {
            Func<CancellationToken,Task> cleanup;
            await host.Gate.WaitAsync(ct);
            try {
                if (host.StartupState != HostInfo.Ready) throw new InvalidOperationException(host.StartupState);
                await host.DetachAccount(await host.List(ct), id);
                cleanup = SignIn.PrepareDisconnect((legacy,token) => SignIn.OpenIdentityAsync(Api.SendAsync,id,legacy,token),Credentials,id);
                var root = ProductRoot; Connections.SetConnected(ProductRoot,ref root,id,false); Verified.TryRemove(id,out _); host.Changed();
            } finally { host.Gate.Release(); }
            try { await cleanup(ct); return null; }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return RunLog.FailureTag(e); }
        }
    }

    internal async Task<PairDef> Add(Host host,AddPair p,CancellationToken ct) {
        if (!Directory.Exists(p.Local) || !Path.IsPathFullyQualified(p.Local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing,(TextArg.Path,p.Local)));
        if (p.Ignores?.Any(i => i == null || i.Value == null) == true) throw new ArgumentException(nameof(p.Ignores));
        var (policy,oneSide) = FolderStatePlan.Choices(p.FirstSync,p.OneSide,host.Settings);
        var pair = new PairDef(ResourceNames.NewId(),p.Name,PathNames.NormalizeLocalPath(p.Local),DropboxRoot(p.Remote),
            DropboxProtocol.ProviderId,p.Account,new([],IgnoreRule.Normalize(p.Ignores ?? []),FirstSyncs:[new("",policy,oneSide)]),null,null);
        var reader = host.RootReader(pair); pair = pair with { Roots = await Host.ReadRootsAsync(host.LocalFiles,pair.LocalRoot,pair.RemoteRoot,reader,ct) };
        await host.Gate.WaitAsync(ct);
        try { if (host.StartupState != HostInfo.Ready || !host.StillBound(pair,reader)) throw new InvalidDataException(nameof(p.Account));
            await host.Add(pair,ct); host.Changed(); return host.Store!.Pairs.Find(pair.Id)!; }
        finally { host.Gate.Release(); }
    }
    private static string DropboxRoot(string remote) => !remote.StartsWith('/') ? throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid,(TextArg.Path,remote))) :
        remote.Trim('/').Length == 0 ? "/" : "/"+PathNames.NormalizeRelative(remote);
    /// <summary>Accepts the roots read now; with an account and its Dropbox folder, moves a pair whose first sync never completed there and starts it afresh.</summary>
    internal static async Task<PairDef> AcceptRoots(Host host,string id,FirstSyncRange? first,CancellationToken ct,(string Account,string Remote)? endpoint = null) {
        PairDef Current() => host.Store?.Pairs.Find(id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)));
        var original = Current(); var target = endpoint is var (account,remote) ? original with { ConnectionId = account, RemoteRoot = DropboxRoot(remote) } : original;
        // The pair's own account and Dropbox folder is no move: nothing is done. A locked pair's move is refused before anything is read,
        // drained, downloaded or unregistered. Start over is asked for without an endpoint.
        if (endpoint != null && target.ConnectionId == original.ConnectionId && PathNames.Comparer.Equals(target.RemoteRoot, original.RemoteRoot)) return original;
        if (endpoint != null && original.Rules.FirstSynced) throw new InvalidDataException(Text.Get(TextKey.PairAccountLocked,(TextArg.Pair,id)));
        var reader = host.RootReader(target);
        var ids = await Host.ReadRootsAsync(host.LocalFiles,target.LocalRoot,target.RemoteRoot,reader,ct);
        await host.Gate.WaitAsync(ct);
        try { var pair = Current();
            if (host.StartupState != HostInfo.Ready || !host.StillBound(target,reader) || pair.ConnectionId != original.ConnectionId || pair.LocalRoot != original.LocalRoot || pair.RemoteRoot != original.RemoteRoot || pair.Roots != original.Roots) throw new InvalidDataException(nameof(pair.Roots));
            await host.Root(pair with { ConnectionId = target.ConnectionId, RemoteRoot = target.RemoteRoot },first,ids,ct); host.Changed(); return Current(); }
        finally { host.Gate.Release(); }
    }

    private static InvalidDataException Refused(string path) => new(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, path)));

    internal static async Task DeleteNotice(Host host, PairDef pair, ItemRow row, string version, CancellationToken ct)
    {
#if !WINDOWS
        await Task.CompletedTask; throw Refused(row.Path); // Only the Windows Recycle Bin refuses a version, so nothing elsewhere is bound to delete.
#else
        using var hash = new ContentHash();
        await SyncShark.Core.Act.RecycleRefusal.Delete(pair, row, version, hash, async discard => {
            await host.Gate.WaitAsync(ct);
            try {
                if (host.Store == null || !await host.Store.Pairs.WithVisibleNoticeAsync(pair.Id, row.Path, discard, ct))
                    throw Refused(row.Path);
                await host.Retry(pair.Id, row.Path, ct);
            } finally { host.Gate.Release(); }
        }, ct);
#endif
    }
}
