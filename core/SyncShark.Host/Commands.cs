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

    private async Task<string> Connect(CancellationToken ct)
    {
        var account = await (openBrowser == null ? signIn.ConnectAccountAsync(Api, ct) : signIn.ConnectAccountAsync(Api, ct, openBrowser));
        var root = ProductRoot;
        Connections.SetConnected(ProductRoot, ref root, account.ConnectionId, true);
        Verified[account.ConnectionId] = (account.AccountId, account.RootNamespaceId, account.HomeNamespaceId);
        return account.ConnectionId;
    }

    private async Task Disconnect(Host host, IReadOnlyList<PairDef> pairs, string id, CancellationToken ct)
    {
        _ = CredentialStore.AccountTarget(id);
        await host.DetachAccount(pairs, id);
        var root = ProductRoot;
        Connections.SetConnected(ProductRoot, ref root, id, false);
        Verified.TryRemove(id, out _);
        await SignIn.DisconnectAsync((legacy, token) => SignIn.OpenIdentityAsync(Api.SendAsync, id, legacy, token), Credentials, id, ct);
    }

    // Dispatch holds one membership gate for every command, releasing it before a deferred repair or confirmed deletion.
    public async Task<int> ExecuteAsync(string[] args, Host host, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var cmd = CliSyntax.Parse(args, out var problem);
        if (cmd == null || !OptionKeys.AcceptsChoice(cmd)) { await error.WriteLineAsync(problem ?? CliSyntax.Help()); return CliSyntax.UsageExitCode; }
        if (cmd.CommandKey == CommandKeys.HostStop) { host.StopIntake(); return CliSyntax.SuccessExitCode; }
        Task<int>? repair = null;
        Func<Task>? delete = null;
        try {
            await host.Gate.WaitAsync(ct);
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
                    case CommandKeys.PairsAdd:
                        var remote = Value(OptionKeys.Path); var local = Value(OptionKeys.Local);
                        if (!Directory.Exists(local) || !Path.IsPathFullyQualified(local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing, (TextArg.Path, local)));
                        if (!remote.StartsWith('/')) throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid, (TextArg.Path, remote)));
                        if (remote.Trim('/').Length != 0) remote = "/" + PathNames.NormalizeRelative(remote);
                        var policy = cmd.Value(OptionKeys.FirstSync) switch { OptionKeys.PcValue => FirstRunPolicy.LocalWins, OptionKeys.DropboxValue => FirstRunPolicy.DropboxWins,
                            OptionKeys.NewestValue => FirstRunPolicy.NewestWins, _ => host.Settings.DefaultFirstRunPolicy };
                        var added = new PairDef(ResourceNames.NewId(), Value(OptionKeys.Name), true, PathNames.NormalizeLocalPath(local), remote,
                            DropboxProtocol.ProviderId, Value(OptionKeys.Account), new([], []), policy, false, null, null);
                        await host.Add(added, ct); await output.WriteLineAsync(CommandText.Pair(added)); break;
                    case CommandKeys.PairsRemove:
                        var result = await host.Remove(id!, cmd.Value(OptionKeys.Choice), ct);
                        await output.WriteLineAsync(result); break;
                    case CommandKeys.MakeOnlineOnly: case CommandKeys.KeepOnThisPc:
                        host.Pin(pair!, Rel(), cmd.CommandKey == CommandKeys.KeepOnThisPc);
                        await output.WriteLineAsync(Text.Get(TextKey.OnlineOnlyMarked)); break;
                    case CommandKeys.PairsNewFiles:
                        await host.Rules(pair!, pair!.Rules with {NewFilesOnlineOnly = Value(OptionKeys.Choice) == OptionKeys.OnlineOnlyValue}, "", ct); break;
                    case CommandKeys.OnlineOnlyList: await host.OnlineOnlyList(pair, output, ct); break;
                    case CommandKeys.PairsEnable: case CommandKeys.PairsDisable:
                        await host.Store!.Pairs.SetEnabledAsync(id!, cmd.CommandKey == CommandKeys.PairsEnable, ct); await host.Restart(id!, ct); break;
                    case CommandKeys.PairsRoot: await host.Root(pair!, Value(OptionKeys.Choice) == OptionKeys.KeepValue, ct); break;
                    case CommandKeys.PairsExclude: case CommandKeys.PairsInclude:
                        var rel = Rel(); var side = Value(OptionKeys.Side) == OptionKeys.LocalValue ? Side.Local : Side.Remote;
                        var rules = pair!.Rules.Exclusions.Where(e => e.Side != side || !PathNames.Same(e.Path, rel));
                        if (cmd.CommandKey == CommandKeys.PairsExclude) rules = rules.Append(new(side, rel));
                        await host.Rules(pair, pair.Rules with {Exclusions = rules.ToArray()}, PathNames.Key(rel), ct); break;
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
                    case CommandKeys.AccountsConnect: await output.WriteLineAsync(await Connect(ct)); break;
                    case CommandKeys.AccountsDisconnect: await Disconnect(host, pairs, Value(OptionKeys.Account), ct); break;
                    default: return CliSyntax.UsageExitCode;
                }
            } finally { host.Gate.Release(); }
            if (delete != null) await delete();
            return repair == null ? CliSyntax.SuccessExitCode : await repair;
        } catch (Exception e) when (e is ArgumentException or InvalidDataException) {
            await error.WriteLineAsync(e.Message); return CliSyntax.UsageExitCode;
        } catch (NotImplementedException) { await error.WriteLineAsync(Text.Get(TextKey.CommandNotImplemented)); return CliSyntax.TransientExitCode; }
    }

    private static InvalidDataException Refused(string path) => new(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, path)));

    private static async Task DeleteNotice(Host host, PairDef pair, ItemRow row, string version, CancellationToken ct)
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
