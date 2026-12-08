using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Applies account, root and confirmed notice changes for the typed host API.</summary>
public sealed class Commands
{
    private static readonly Lazy<DropboxApi> DefaultApi = new(() => {
        var settings = SettingsParser.Load();
        return new DropboxApi(DropboxHttp.CreateClient(settings), settings.Clock, settings, new Host.DiagnosticLog());
    });
    internal DropboxApi Api { get; }
    internal CredentialStore Credentials { get; }
    internal Connections Connections { get; } = new();
    internal string ProductRoot { get; }
    internal System.Collections.Concurrent.ConcurrentDictionary<string, (string AccountId, string RootNamespaceId, string HomeNamespaceId)> Verified { get; } = new();
    private readonly SignIn signIn;
    private readonly Action<Uri>? openBrowser;

    public Commands() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ResourceNames.ProductFolder), DefaultApi.Value, new CredentialStore()) { }
    internal Commands(string root, DropboxApi api, CredentialStore credentials, Action<Uri>? openBrowser = null)
    {
        (ProductRoot, Api, Credentials, this.openBrowser) = (root, api, credentials, openBrowser);
        signIn = new SignIn(credentials);
    }

    internal Task<ApiResult> Connect(Host host,CancellationToken ct) => signIn.PrepareAccountAsync(Api,ct,openBrowser,async (id,account,ns,home,name,refresh,token) => {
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
                    return new AccountInfo(a.Key, a.Value ?? facts.DisplayName, facts.Used, facts.Total, facts.AccountType, DropboxProtocol.ProviderId);
                } catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested) {
                    new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
                    return new AccountInfo(a.Key, a.Value, Provider: DropboxProtocol.ProviderId);
                }
            }));
            return new(ApiResult.Ok, rows);
        } finally { nameReads.Release(); }
    }

    internal async Task<string?> Disconnect(Host host,string id,CancellationToken ct) {
        _ = CredentialStore.AccountTarget(id);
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

    internal async Task<PairDef> Add(Host host,AddPair p,CancellationToken ct) {
        if (!Directory.Exists(p.Local) || !Path.IsPathFullyQualified(p.Local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing,(TextArg.Path,p.Local)));
        if (!p.Remote.StartsWith('/')) throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid,(TextArg.Path,p.Remote)));
        ArgumentException.ThrowIfNullOrWhiteSpace(p.Name);
        var policy = p.FirstSync switch { null => host.Settings.DefaultFirstRunPolicy, OptionKeys.PcValue => FirstRunPolicy.LocalWins,
            OptionKeys.DropboxValue => FirstRunPolicy.DropboxWins,OptionKeys.NewestValue => FirstRunPolicy.NewestWins, _ => throw new ArgumentException(nameof(p.FirstSync)) };
        var pair = new PairDef(ResourceNames.NewId(),p.Name,true,PathNames.NormalizeLocalPath(p.Local),p.Remote.Trim('/').Length == 0 ? "/" : "/"+PathNames.NormalizeRelative(p.Remote),
            DropboxProtocol.ProviderId,p.Account,new([],[]),policy,false,null,null);
        var reader = host.RootReader(pair); pair = pair with { Roots = await Host.ReadRootsAsync(pair.LocalRoot,pair.RemoteRoot,reader,ct) };
        await host.Gate.WaitAsync(ct);
        try { if (host.StartupState != HostInfo.Ready || !host.StillBound(pair,reader)) throw new InvalidDataException(nameof(p.Account));
            await host.Add(pair,ct); host.Changed(); return host.Store!.Pairs.Find(pair.Id)!; }
        finally { host.Gate.Release(); }
    }
    internal static async Task<PairDef> AcceptRoots(Host host,string id,bool keep,CancellationToken ct) {
        PairDef Current() => host.Store?.Pairs.Find(id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)));
        var original = Current(); var reader = host.RootReader(original);
        var ids = await Host.ReadRootsAsync(original.LocalRoot,original.RemoteRoot,reader,ct);
        await host.Gate.WaitAsync(ct);
        try { var pair = Current();
            if (host.StartupState != HostInfo.Ready || !host.StillBound(pair,reader) || pair.LocalRoot != original.LocalRoot || pair.RemoteRoot != original.RemoteRoot || pair.Roots != original.Roots) throw new InvalidDataException(nameof(pair.Roots));
            await host.Root(pair,keep,ids,ct); host.Changed(); return Current(); }
        finally { host.Gate.Release(); }
    }

    private static InvalidDataException Refused(string path) => new(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, path)));

    internal static async Task DeleteNotice(Host host, PairDef pair, ItemRow row, string version, CancellationToken ct)
    {
        using var hash = new ContentHash();
        await SyncShark.Core.Act.RecycleRefusal.Delete(pair, row, version, hash, async discard => {
            await host.Gate.WaitAsync(ct);
            try {
                if (host.Store == null || !await host.Store.Pairs.WithVisibleNoticeAsync(pair.Id, row.Path, discard, ct))
                    throw Refused(row.Path);
                await host.Retry(pair.Id, row.Path, ct);
            } finally { host.Gate.Release(); }
        }, ct);
    }
}
