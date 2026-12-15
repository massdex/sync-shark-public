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
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DropboxApi> linked = new(StringComparer.Ordinal);
    private DropboxApi NewScope() => Api.CreateAccountScope(new Host.DiagnosticLog(), null, string.Empty);
    private DropboxApi Linked(string id) => linked.GetOrAdd(id, _ => NewScope());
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

    /// <summary>The Dropbox reader, writer and file actions for one connected account: the provider factory an attached <see cref="Host"/> takes.</summary>
    public (IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files) ProviderFor(string connectionId, CancellationToken ct)
    {
        if (!Connections.Read(ProductRoot).Contains(connectionId, StringComparer.Ordinal))
            throw new DropboxCredentialUnavailableException(connectionId);
        // The host's synchronous provider factory runs once per connection, not once per pair or request.
        var authorization = Linked(connectionId);
        var identity = Verified.TryGetValue(connectionId, out var known) ? known :
            // Off the caller's context: an app's UI thread blocked here could never run the verification's continuations.
            Task.Run(() => SignIn.VerifyAccountAsync(authorization.SendAsync, Credentials, connectionId, ct, observing: true, name => RememberName(connectionId,name)), ct).GetAwaiter().GetResult();
        var token = SignIn.AccessTokenSource(authorization, Credentials, connectionId,
            identity.AccountId, identity.RootNamespaceId, identity.HomeNamespaceId);
        var scope = authorization.WithBearer(token, identity.RootNamespaceId);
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
    private static ApiResult Failed(string status,object? value,string tag,TextKey reason) {
        var line = reason + "; " + tag; new Host.DiagnosticLog().Line(line);
        return new(status,value,line,reason);
    }

    private Task<ApiResult> Admit(Host host,CancellationToken ct) => signIn.PrepareAccountAsync(NewScope(),ct,async (id,account,ns,home,name,refresh,token) => {
        await host.Gate.WaitAsync(token);
        try {
            if (host.StartupState != HostInfo.Ready) throw new InvalidOperationException(host.StartupState);
            var root = ProductRoot; Credentials.Save(id,refresh);
            var accountId = new AccountId(id);
            try { Connections.SetConnected(ProductRoot,ref root,id,true,name); LogFiles.Result(nameof(Connections.SetConnected),nameof(Connect)); }
            catch (Exception e) when (e is not OutOfMemoryException) { return new ApiResult(ApiResult.Partial,accountId,RunLog.FailureTag(e)); }
            Verified[id] = (account,ns,home); host.Changed();
            foreach (var pair in await host.List(CancellationToken.None)) {
                if (pair.ConnectionId != id || pair.Rules.Paused) continue;
                try {
                    await host.Launch(pair, CancellationToken.None);
                } catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) {
                    var cause = e switch {
                        ItemFailedException item => item.Cause,
                        RemoteReadStoppedException remote => remote.Cause,
                        _ => TextKey.PairNotSyncing
                    };
                    var log = new Host.DiagnosticLog();
                    log.Line(RunLog.FailureTag(e));
                    try { await host.Store!.Pairs.SetPairErrorAsync(pair.Id, cause.ToString(), CancellationToken.None); }
                    catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) { log.Line(RunLog.FailureTag(error)); }
                    try { await host.Pause(pair, true, CancellationToken.None); }
                    catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) { log.Line(RunLog.FailureTag(error)); }
                }
            }
            return new(ApiResult.Ok,accountId);
        } finally { host.Gate.Release(); }
    });

    private void RememberName(string id,string name) {
        try { Connections.RememberName(ProductRoot,id,name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { new Host.DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }

    // Account reads never hold the engine's mutation gate while contacting Dropbox.
    internal async Task<ApiResult> Accounts(CancellationToken ct, string? id = null) {
        ct.ThrowIfCancellationRequested();
        var accounts = Connections.ReadAccounts(ProductRoot);
        var rows = await Task.WhenAll(accounts.Where(a => id == null || a.Key == id).Select(async a => {
            try {
                var facts = await SignIn.AccountFactsAsync(Linked(a.Key), new Host.DiagnosticLog(), Credentials, a.Key, ct);
                if (a.Value == null && facts.DisplayName is {} name) RememberName(a.Key, name);
                return new AccountInfo(a.Key, a.Value ?? facts.DisplayName, facts.Used, facts.Total, facts.AccountType, DropboxProtocol.ProviderId, Verified: true);
            } catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) {
                new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
                return new AccountInfo(a.Key, a.Value, Provider: DropboxProtocol.ProviderId,
                    Verified: e.GetBaseException() is DropboxCredentialUnavailableException or DropboxIdentityRejectedException ? false : null);
            }
        }));
        return new(ApiResult.Ok, rows);
    }

    internal async Task<string?> Disconnect(Host host,string id,CancellationToken ct) {
        _ = CredentialStore.AccountTarget(id);
#if WINDOWS
        return await host.Drives.DisconnectDrive(id,Revoke,ct);
#else
        return await Revoke();
#endif
        async Task<string?> Revoke() {
            Func<CancellationToken,Task> cleanup;
            await host.Gate.WaitAsync(ct);
            try {
                if (host.StartupState != HostInfo.Ready) throw new InvalidOperationException(host.StartupState);
                await host.DetachAccount(await host.List(ct), id);
                var authorization = Linked(id);
                cleanup = SignIn.PrepareDisconnect((legacy,token) => SignIn.OpenIdentityAsync(authorization.SendAsync,id,legacy,token),Credentials,id);
                var root = ProductRoot; Connections.SetConnected(ProductRoot,ref root,id,false); LogFiles.Result(nameof(Connections.SetConnected),nameof(Disconnect)); Verified.TryRemove(id,out _); linked.TryRemove(id,out _); host.Changed();
            } finally { host.Gate.Release(); }
            try { await cleanup(ct); return null; }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return RunLog.FailureTag(e); }
        }
    }

    internal async Task<ApiResult> Add(Host host,AddPair p,CancellationToken ct) {
        if (!host.LocalFiles.RootExists(p.Local) || !Path.IsPathFullyQualified(p.Local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing,(TextArg.Path,p.Local)));
        if (p.Ignores?.Any(i => i == null || i.Value == null) == true) return new(ApiResult.Invalid,Refusal:TextKey.InvalidIgnoreValue);
        var (policy,oneSide) = FolderStatePlan.Choices(p.FirstSync,p.OneSide,host.Settings);
        var pair = new PairDef(ResourceNames.NewId(),p.Name,PathNames.NormalizeLocalPath(p.Local),DropboxRoot(p.Remote),
            DropboxProtocol.ProviderId,p.Account,new([],IgnoreRule.Normalize(p.Ignores ?? []),FirstSyncs:[new("",policy,oneSide)]),null,null);
        var scope = NewScope(host, pair, p.Rows);
        if (p.Preview) return new(ApiResult.Ok,scope);
        pair = pair with { Rules = scope.Rules };
        var reader = host.RootReader(pair,ct);
        var (roots, type) = await Host.ReadRootsAsync(host.LocalFiles,pair.LocalRoot,pair.RemoteRoot,reader,ct);
        pair = pair with { Roots = roots, LocalDriveType = type };
        await host.Gate.WaitAsync(ct);
        try { if (host.StartupState != HostInfo.Ready || !host.Providers.StillBound(pair,reader)) return new(ApiResult.Refused,Refusal:TextKey.PairAddInterrupted);
            await host.Add(pair,ct); host.Changed(); return new(ApiResult.Ok,host.Store!.Pairs.Find(pair.Id)!); }
        finally { host.Gate.Release(); }
    }
    private static string DropboxRoot(string remote) => !remote.StartsWith('/') ? throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid,(TextArg.Path,remote))) :
        remote.Trim('/').Length == 0 ? "/" : "/"+PathNames.NormalizeRelative(remote);
    private static FolderStates NewScope(Host host, PairDef pair, FolderStateChange[]? changes) {
        var rows = (changes ?? []).Select(c => FolderStatePlan.Parse(c, host.Settings)).ToArray();
        if (rows.Any(r => r.Notice != null || r.Target == null && !r.Synced)) throw new ArgumentException(nameof(changes));
        var plan = new FolderStatePlan(pair, _ => null, host.Settings.Clock.GetUtcNow()).Apply(rows, new(new HashSet<string>(), _ => []));
        return new(plan.Rows, plan.Rules);
    }

    internal static async Task<object> AcceptRoots(Host host, AcceptRoots request, FirstSyncRange? first, CancellationToken ct) {
        var id = request.Id;
        PairDef Current() => host.Store?.Pairs.Find(id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)));
        var original = Current();
        if(request.ExpectedRoots!=null && request.ExpectedRoots!=original.Roots) throw new InvalidDataException(nameof(request.ExpectedRoots));
        if (request.Local != null && !Path.IsPathFullyQualified(request.Local)) throw new ArgumentException(nameof(request.Local));
        var target = original with { LocalRoot = request.Local is {} local ? PathNames.NormalizeLocalPath(local) : original.LocalRoot,
            ConnectionId = request.Account ?? original.ConnectionId, RemoteRoot = request.Remote is {} remote ? DropboxRoot(remote) : original.RemoteRoot };
        bool moved = !target.SameEndpoints(original);
        if (!moved && (request.Account != null || request.Local != null)) {
            if (request.Preview || request.Rows != null) throw new InvalidDataException(ApiResult.Stale);
            return original;
        }
        if (moved) {
            if (first is not { Path.Length: 0 }) throw new ArgumentException(nameof(first));
            target = target with { Rules = original.Rules with { Exclusions = [], FirstSyncs = [first], Removals = [], FirstSynced = false } };
            var scope = NewScope(host, target, request.Rows);
            if (request.Preview) return scope;
            target = target with { Rules = scope.Rules };
        } else if (request.Rows != null || request.Preview) throw new ArgumentException(nameof(request.Rows));
        var reader = host.RootReader(target,ct);
        var sample = await Host.ReadRootsAsync(host.LocalFiles,target.LocalRoot,target.RemoteRoot,reader,ct);
        await host.Gate.WaitAsync(ct);
        try { var pair = Current();
            if (host.StartupState != HostInfo.Ready || !host.Providers.StillBound(target,reader) || !pair.SameEndpoints(original) || pair.Roots != original.Roots) throw new InvalidDataException(nameof(pair.Roots));
            await host.Root(moved ? target with { LocalDriveType = sample.Type, Rules = pair.Rules with { Exclusions = target.Rules.Exclusions, FirstSyncs = [first!], Removals = [], FirstSynced = false } } : pair,first,sample,ct); host.Changed(); return Current(); }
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
                Cli.Shared.LogFiles.Result(nameof(DeleteNotice),nameof(Outcome.Done),row.Path,pair.Id);
                await host.Retry(pair.Id, row.Path, ct);
            } finally { host.Gate.Release(); }
        }, ct);
#endif
    }
}
