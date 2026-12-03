using SyncShark.Cli.Shared;
using SyncShark.Core.Loop;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Dispatches the shared CLI grammar. A waiting repair does not own the membership gate.</summary>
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

    internal Task<SyncShark.Cli.Shared.Api.ApiResult> Connect(Host host,CancellationToken ct) => signIn.PrepareAccountAsync(Api,ct,openBrowser,async (id,account,ns,home,refresh,token) => {
        await host.Gate.WaitAsync(token);
        try {
            if (host.StartupState != "ready") throw new InvalidOperationException(host.StartupState);
            var root = ProductRoot; Credentials.Save(id,refresh);
            var accountId = new SyncShark.Cli.Shared.Api.AccountId(id);
            try { Connections.SetConnected(ProductRoot,ref root,id,true); }
            catch (Exception e) when (e is not OutOfMemoryException) { return new SyncShark.Cli.Shared.Api.ApiResult("partial",accountId,RunLog.FailureTag(e)); }
            Verified[id] = (account,ns,home); host.Changed(); return new("ok",accountId);
        } finally { host.Gate.Release(); }
    });

    internal async Task<string?> Disconnect(Host host,string id,CancellationToken ct) {
        _ = CredentialStore.AccountTarget(id);
        Func<CancellationToken,Task> cleanup;
        await host.Gate.WaitAsync(ct);
        try {
            if (host.StartupState != "ready") throw new InvalidOperationException(host.StartupState);
            await host.DetachAccount(await host.List(ct), id);
            cleanup = SignIn.PrepareDisconnect((legacy,token) => SignIn.OpenIdentityAsync(Api.SendAsync,id,legacy,token),Credentials,id);
            var root = ProductRoot; Connections.SetConnected(ProductRoot,ref root,id,false); Verified.TryRemove(id,out _); host.Changed();
        } finally { host.Gate.Release(); }
        try { await cleanup(ct); return null; }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return RunLog.FailureTag(e); }
    }

    internal async Task<PairDef> Add(Host host,SyncShark.Cli.Shared.Api.AddPair p,CancellationToken ct) {
        if (!Directory.Exists(p.Local) || !Path.IsPathFullyQualified(p.Local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing,(TextArg.Path,p.Local)));
        if (!p.Remote.StartsWith('/')) throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid,(TextArg.Path,p.Remote)));
        ArgumentException.ThrowIfNullOrWhiteSpace(p.Name);
        var policy = p.FirstSync switch { null => host.Settings.DefaultFirstRunPolicy, OptionKeys.PcValue => FirstRunPolicy.LocalWins,
            OptionKeys.DropboxValue => FirstRunPolicy.DropboxWins,OptionKeys.NewestValue => FirstRunPolicy.NewestWins, _ => throw new ArgumentException(nameof(p.FirstSync)) };
        var pair = new PairDef(ResourceNames.NewId(),p.Name,true,PathNames.NormalizeLocalPath(p.Local),p.Remote.Trim('/').Length == 0 ? "/" : "/"+PathNames.NormalizeRelative(p.Remote),
            DropboxProtocol.ProviderId,p.Account,new([],[]),policy,false,null,null);
        var reader = host.RootReader(pair); pair = pair with { Roots = await Host.ReadRootsAsync(pair.LocalRoot,pair.RemoteRoot,reader,ct) };
        await host.Gate.WaitAsync(ct);
        try { if (host.StartupState != "ready" || !host.StillBound(pair,reader)) throw new InvalidDataException(nameof(p.Account));
            await host.Add(pair,ct); host.Changed(); return host.Store!.Pairs.Find(pair.Id)!; }
        finally { host.Gate.Release(); }
    }
    internal static async Task<PairDef> AcceptRoots(Host host,string id,bool keep,CancellationToken ct) {
        PairDef Current() => host.Store?.Pairs.Find(id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)));
        var original = Current(); var reader = host.RootReader(original);
        var ids = await Host.ReadRootsAsync(original.LocalRoot,original.RemoteRoot,reader,ct);
        await host.Gate.WaitAsync(ct);
        try { var pair = Current();
            if (host.StartupState != "ready" || !host.StillBound(pair,reader) || pair.LocalRoot != original.LocalRoot || pair.RemoteRoot != original.RemoteRoot || pair.Roots != original.Roots) throw new InvalidDataException(nameof(pair.Roots));
            await host.Root(pair,keep,ids,ct); host.Changed(); return Current(); }
        finally { host.Gate.Release(); }
    }

    // Reads observe committed state; only local mutations serialize.
    public async Task<int> ExecuteAsync(string[] args, Host host, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var cmd = CliSyntax.Parse(args, out var problem);
        if (cmd == null || !OptionKeys.AcceptsChoice(cmd)) { await error.WriteLineAsync(problem ?? CliSyntax.Help()); return CliSyntax.UsageExitCode; }
        if (cmd.CommandKey == CommandKeys.HostStop) { host.StopIntake(); return CliSyntax.SuccessExitCode; }
        Task<int>? repair = null;
        Func<Task>? delete = null;
        try {
            if (host.Refusal == null && cmd.CommandKey == CommandKeys.AccountsConnect) {
                var result = await Connect(host,ct);
                if (result.Status != "ok") { await error.WriteLineAsync(result.Reason); return CliSyntax.TransientExitCode; }
                await output.WriteLineAsync(((SyncShark.Cli.Shared.Api.AccountId)result.Value!).Id); return CliSyntax.SuccessExitCode;
            }
            if (host.Refusal == null && cmd.CommandKey == CommandKeys.AccountsDisconnect) {
                if (await Disconnect(host,cmd.Value(OptionKeys.Account)!,ct) is {} issue) { await error.WriteLineAsync(issue); return CliSyntax.TransientExitCode; }
                return CliSyntax.SuccessExitCode;
            }
            if (host.Refusal == null && cmd.CommandKey == CommandKeys.PairsAdd) {
                var added = await Add(host,new(cmd.Value(OptionKeys.Name)!,cmd.Value(OptionKeys.Local)!,cmd.Value(OptionKeys.Path)!,cmd.Value(OptionKeys.Account)!,cmd.Value(OptionKeys.FirstSync)),ct);
                await output.WriteLineAsync(CommandText.Pair(added)); return CliSyntax.SuccessExitCode;
            }
            if (host.Refusal == null && cmd.CommandKey == CommandKeys.PairsRoot) {
                await AcceptRoots(host,cmd.Value(OptionKeys.Pair)!,cmd.Value(OptionKeys.Choice) == OptionKeys.KeepValue,ct); return CliSyntax.SuccessExitCode;
            }
            bool mutate = !CliSyntax.IsRead(cmd.CommandKey);
            if (mutate) await host.Gate.WaitAsync(ct);
            try {
                if (host.Refusal is {} refusal) {
                    await (cmd.CommandKey == CommandKeys.Status ? output : error).WriteLineAsync(refusal);
                    return cmd.CommandKey == CommandKeys.Status ? CliSyntax.SuccessExitCode : CliSyntax.TransientExitCode;
                }
                var id = cmd.Value(OptionKeys.Pair);
                var pairs = await host.List(ct);
                var pair = id == null ? null : pairs.FirstOrDefault(p => p.Id == id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown, (TextArg.Pair, id)));
                string Value(string key) => cmd.Value(key)!;
                string Rel() => PathNames.NormalizeCommandPath(Value(OptionKeys.Rel));
                switch (cmd.CommandKey) {
                    case CommandKeys.HostStart: await host.StartLocked(ct); break;
                    case CommandKeys.PairsList:
                        if (pairs.Count == 0) await output.WriteLineAsync(Text.Get(TextKey.NoPairsYet));
                        foreach (var p in pairs) await output.WriteLineAsync(CommandText.Pair(p));
                        break;
                    case CommandKeys.PairsRemove:
                        var result = await host.Remove(id!, cmd.Value(OptionKeys.Choice), ct);
                        await output.WriteLineAsync(result.Effect switch {
                            "needsChoice" => Text.Get(TextKey.OnlineOnlyRemoveChoices), "cancelled" => Text.Get(TextKey.ResultPairNotRemoved,(TextArg.Pair,id!), (TextArg.Reason,OptionKeys.CancelValue)),
                            "removed" => Text.Get(TextKey.ResultPairRemoved,(TextArg.Pair,id!)), _ => Text.Get(TextKey.HumanResultForgotten) }); break;
                    case CommandKeys.MakeOnlineOnly: case CommandKeys.KeepOnThisPc:
                        host.Pin(pair!, Rel(), cmd.CommandKey == CommandKeys.KeepOnThisPc);
                        await output.WriteLineAsync(Text.Get(TextKey.OnlineOnlyMarked)); break;
                    case CommandKeys.PairsNewFiles:
                        await host.Rules(pair!, pair!.Rules with {NewFilesOnlineOnly = Value(OptionKeys.Choice) == OptionKeys.OnlineOnlyValue}, "", ct); break;
                    case CommandKeys.OnlineOnlyList: await host.OnlineOnlyList(pair, output, ct); break;
                    case CommandKeys.PairsEnable: case CommandKeys.PairsDisable:
                        await host.Store!.Pairs.SetEnabledAsync(id!, cmd.CommandKey == CommandKeys.PairsEnable, ct); await host.Restart(id!, ct); break;
                    case CommandKeys.PairsExclude: case CommandKeys.PairsInclude:
                        var rel = Rel(); var side = Value(OptionKeys.Side) == OptionKeys.LocalValue ? Side.Local : Side.Remote;
                        await host.Exclusion(pair!,side,rel,cmd.CommandKey == CommandKeys.PairsExclude,ct); break;
                    case CommandKeys.PairsExclusions:
                        foreach (var rule in pair!.Rules.Exclusions) await output.WriteLineAsync(CommandText.Excluded(rule)); break;
                    case CommandKeys.IgnoresList: await output.WriteLineAsync(CommandText.Ignores(pair!)); break;
                    case CommandKeys.IgnoresSet: await host.Rules(pair!, pair!.Rules with {Ignores = IgnoreRule.Normalize(IgnoreRule.ParseForEdit(Value(OptionKeys.Rules)))}, "", ct); break;
                    case CommandKeys.Pause: case CommandKeys.Resume: await host.Pause(id, cmd.CommandKey == CommandKeys.Pause, ct); break;
                    case CommandKeys.Status:
                        if (pairs.Count == 0) await output.WriteLineAsync(Text.Get(TextKey.NoPairsYet));
                        bool diskFull = false;
                        foreach (var p in pairs.Where(p => id == null || p.Id == id)) {
                            diskFull |= host.Progress(p.Id)?.Phase == PairPhase.DiskFull;
                            await output.WriteLineAsync(await Status.Line(p, await host.LastRepairEnd(p.Id, ct), host.Store!.Pairs, ct));
                            if (p.LastError != null) await output.WriteLineAsync(p.LastError);
                            foreach (var rule in p.Rules.Exclusions) await output.WriteLineAsync(CommandText.Excluded(rule));
                        }
                        if (diskFull) await output.WriteLineAsync(Text.Get(TextKey.StatusDiskFull));
                        break;
                    case CommandKeys.Repair: repair = host.Repair(pair!, cmd.Flag(OptionKeys.ShowFiles), output, ct); break;
                    case CommandKeys.IgnoredNotices: case CommandKeys.Notices:
                        var hidden = cmd.CommandKey == CommandKeys.IgnoredNotices;
                        await foreach (var n in host.Store!.Pairs.NoticesAsync(id, ct, hidden))
                            await Render.Notice(n, pair!, host.Store.Observed, output, ct, hidden);
                        break;
                    case CommandKeys.DeleteNotice:
                        var target = Rel();
                        var row = host.Store!.Pairs.VisibleNotice(id!, target) ?? throw Refused(target);
                        delete = () => DeleteNotice(host, pair!, row, Value(OptionKeys.Version), ct); break;
                    case CommandKeys.Retry: case CommandKeys.Ignore: case CommandKeys.RestoreNotice:
                        var path = Rel(); var found = cmd.CommandKey == CommandKeys.Retry ? await host.Retry(id!, path, ct) : await host.Store!.Pairs.IgnoreAsync(id!, path, ct, cmd.CommandKey == CommandKeys.Ignore);
                        if (!found) throw new InvalidDataException(Text.Get(TextKey.ItemNotFound, (TextArg.Path, path))); break;
                    default: return CliSyntax.UsageExitCode;
                }
            } finally { if (mutate) host.Gate.Release(); }
            if (delete != null) await delete(); else if (mutate) host.Changed();
            return repair == null ? CliSyntax.SuccessExitCode : await repair;
        } catch (Exception e) when (e is ArgumentException or InvalidDataException) {
            await error.WriteLineAsync(e.Message); return CliSyntax.UsageExitCode;
        } catch (NotImplementedException) { await error.WriteLineAsync(Text.Get(TextKey.CommandNotImplemented)); return CliSyntax.TransientExitCode; }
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
                await host.Retry(pair.Id, row.Path, ct); host.Changed();
            } finally { host.Gate.Release(); }
        }, ct);
    }
}
