using System.Threading.Channels;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using SyncShark.Host;
using static SyncShark.Core.Tests.Harness.SqlTrace;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostContractChecks
{
    // No installed store, pipe or credentials. Conditional open precedes serving, then startup.
    /// <summary>A started host whose one connected account calls Dropbox through <paramref name="http"/>; its writes do too only with <paramref name="writes"/>.</summary>
    internal static async Task<(Fixture Fixture, DropboxProvider Provider, HostApi Api, Commands Commands, string Account)> OverWire(HttpClient http, bool writes = false)
    {
        var scope = DropboxProviderChecks.BoundApi(http, TimeProvider.System).WithFixedToken("fixture", "42");
        var provider = new DropboxProvider(scope, new Dispatcher(scope));
        var fixture = new Fixture(_ => provider, accountFiles: provider, writer: writes ? provider : null);
        await fixture.Start();
        var (api, commands, account) = fixture.Connected(scope);
        return (fixture, provider, api, commands, account);
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public readonly DirectoryInfo Folder = Directory.CreateTempSubdirectory();
        public readonly FakeDropbox Cloud;
        public Server Host { get; private set; }
        internal int TopologyCalls { get; private set; }
        private readonly Func<Server> createHost;
        public Commands Commands { get; set; } = new();
        public bool Stopping { get; private set; }
        public int Providers { get; private set; }
        private readonly string databaseName;
        public string PathToStore => Path.Combine(Folder.FullName, databaseName);
        public readonly string DriveImageRoot;
        public Fixture(Func<FakeDropbox, IRemoteReader>? reader = null, FakeDropbox? cloud = null, Func<ILocalFiles,ILocalFiles>? wrapLocal = null, bool registerShellRoots = false, string? databaseName=null, IAccountFiles? accountFiles=null,
            Func<string, IObservedStore, ILocalObserver>? observe = null, TimeProvider? clock = null, IRemoteWriter? writer = null, string? systemDeviceName = null) {
            this.databaseName=databaseName??ResourceNames.DatabaseFile;
            Cloud = cloud ?? new(TimeProvider.System);
            Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)> Provider(string _) { Providers++; return Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((reader?.Invoke(Cloud) ?? Cloud, writer ?? Cloud, accountFiles)); }
            DriveImageRoot = Folder.CreateSubdirectory("Drive images").FullName;
            var windows = new SyncShark.Core.Act.LocalWrites { DriveImageRoot = DriveImageRoot, RecoveryRoot = Convergence.PcUser.Bin,
                DownloadNotes = ResourceNames.DownloadNotes(PathToStore) };
            var files = wrapLocal?.Invoke(windows) ?? windows;
            createHost = () => new Server(Provider, files, observe ?? Observe, clock == null ? null : SettingsParser.Load() with { Clock = clock }) {
                PublishTopology = _ => { TopologyCalls++; }, EligibleRoot = registerShellRoots ? SyncRoot.Eligible : (_,_) => false, SystemDeviceName = systemDeviceName
            };
            Host = createHost();
        }
        /// <summary>The change journal of a drive, watched as the installed host does.</summary>
        internal static VolumeFeed Observe(string root, IObservedStore store) => new VolumeFeed(root, store, new DiagnosticLog());
        internal Task Stop() => HostWaits.Comes("the fixture's host stopped", Host.StopAsync(default));
        public async Task Restart() { await Stop(); Host = createHost(); await Start(); }
        public string LogFolder => Path.Combine(Folder.FullName, ResourceNames.LogsFolder);
        public async Task Start()
        {
            Db? db = null;
            string? refusal = null;
            try { if (File.Exists(PathToStore)) db = await Db.OpenAsync(PathToStore, Host.LocalFiles, default); }
            catch (InvalidDataException e) { refusal = e.Message; }
            Host.Attach(db, refusal, PathToStore, LogFolder, () => Stopping = true);
            if (refusal == null) await Host.StartAsync(default);
        }
        /// <summary>This host's API with one connected account, whose calls go through <paramref name="scope"/>.</summary>
        internal (HostApi Api, Commands Commands, string Account) Connected(DropboxApi scope)
        {
            var root = Folder.FullName; var commands = new Commands(root, scope, Commands.Credentials);
            var account = Connections.CreateConnectionId("fixture-account");
            commands.Connections.SetConnected(root, ref root, account, true);
            return (new(Host, commands), commands, account);
        }
        public async Task<string> Call(int expected, params string[] args)
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            var result = await FixtureCommand.Run(args, new HostApi(Host,Commands), output, error, default);
            Check.Require(result == expected, $"{string.Join(' ', args)} returned {result}: {error}");
            return output.ToString() + error.ToString();
        }
        /// <summary>The pair with the identities of its two folders, as the app adds it.</summary>
        internal async Task<PairDef> Bound(PairDef pair)
        {
            var (roots, type) = await Host.ReadRoots(pair, default);
            return pair with { Roots = roots, LocalDriveType = type };
        }
        public async Task<PairDef> AddPaused(string name, string account = "account", string? id = null) {
            var pc = Folder.CreateSubdirectory(name).FullName; Cloud.User.CreateFolder("/" + name);
            var pair = new PairDef(id ?? ResourceNames.NewId(),name,pc,"/" + name,Cloud.Provider,account,new([],[],Paused:true,FirstSyncs:[new("",FirstRunPolicy.LocalWins,OneSidePolicy.RespectDeletes,Scanned:true)]),null,null);
            await Host.Add(await Bound(pair),default); return Host.Store!.Pairs.Find(pair.Id)!;
        }
        public async Task<PairDef> Add(string name)
        {
            var pc = Folder.CreateSubdirectory(name).FullName; Cloud.User.CreateFolder("/" + name);
            await Call(0, "pairs", "add", "--name", name, "--path", "/" + name, "--local", pc, "--account", "account", "--first-sync", "pc");
            return (await Host.Store!.Pairs.ListAsync(default)).Single(p => p.Name == name);
        }
        public async ValueTask DisposeAsync()
        {
            IReadOnlyList<PairDef> pairs;
            try { pairs = await Host.List(default); }
            finally { await Stop(); }
            var folder = SyncRoot.Physical(Folder.FullName);
            foreach (var pair in pairs)
                if (PathNames.RelativeUnderLocalRoot(folder, SyncRoot.Physical(pair.LocalRoot)) != null && SyncRoot.Binding(pair) == true)
                    CloudFiles.Unregister(pair.Id);
            Folder.Delete(true);
        }
    }

    /// <summary>A pair moves to a folder in another account, with its own first-sync choices, even after its old first sync.</summary>
    public static async Task AccountChange()
    {
        await using var f = new Fixture(); await f.Start(); f.Cloud.User.CreateFolder("/Elsewhere");
        var pending = await f.AddPaused("Pending");
        await f.Call(0, "pairs", "account", "--pair", pending.Id, "--account", "other", "--path", "/Elsewhere", "--differs", "dropbox");
        var moved = f.Host.Store!.Pairs.Find(pending.Id)!;
        Check.Require(moved is { ConnectionId: "other", RemoteRoot: "/Elsewhere" } && moved.Rules.FirstSyncs.Single() is { Path: "", Differs: FirstRunPolicy.DropboxWins, Scanned: false },
            "Account change before the first sync did not move the pair to the chosen folder or did not start afresh with the given choices");
        // Repeating the move once it completed (e.g. retrying an unconfirmed result) is no move: no root read, no Start over, the cursor stays.
        await f.Host.Store.Pairs.SetRulesAsync(pending.Id, r => r with { FirstSyncs = [], FirstSynced = true }, default);
        await f.Host.Store.Observed.ApplyRemoteAsync(pending.Id, [], "cursor", default); f.Cloud.User.Delete("/Elsewhere");
        await f.Call(0, "pairs", "account", "--pair", pending.Id, "--account", "other", "--path", "/elsewhere");
        Check.Require(f.Host.Store.Pairs.Find(pending.Id)!.Rules.FirstSyncs.Count == 0 && await f.Host.Store.Observed.RemoteCursorAsync(pending.Id, default) == "cursor",
            "Repeating a completed move started the pair over");
        var done = await f.AddPaused("Done");
        await f.Host.Store.Pairs.SetRulesAsync(done.Id, r => r with { FirstSyncs = [], FirstSynced = true }, default);
        await f.Call(0, "pairs", "root", "--pair", done.Id, "--choice", "first-sync");
        f.Cloud.User.CreateFolder("/NewAccount");
        await f.Call(0,"pairs","account","--pair",done.Id,"--account","other","--path","/NewAccount");
        Check.Require(f.Host.Store.Pairs.Find(done.Id) is { ConnectionId:"other", FirstSyncDone:false },"Changing the account must start its own first sync");
        // An unpaused pair whose account was disconnected has no loop; moving it to a connected account starts one.
        // It is unpaused only after the disconnect, so no run completes (and locks) its first sync before the move.
        var running = await f.AddPaused("Running"); f.Cloud.User.CreateFolder("/Moved");
        await f.Host.DetachAccount(await f.Host.List(default), "account"); await f.Host.Store.Pairs.SetPausedAsync([running.Id], false, default);
        Check.Require(f.Host.Progress(running.Id) == null && !f.Host.Store.Pairs.Find(running.Id)!.Rules.FirstSynced, "A disconnected account's pair kept its loop or completed its first sync");
        await f.Call(0, "pairs", "account", "--pair", running.Id, "--account", "other", "--path", "/Moved");
        Check.Require(f.Host.Progress(running.Id) != null, "A moved unpaused pair was left with no loop");
    }
    /// <summary>A pair not created yet lists its chosen PC folder, and folders below it, by absolute path, as a saved pair's PC tree does.</summary>
    public static async Task PcFolderWithoutPair()
    {
        await using var f = new Fixture(); await f.Start();
        var chosen = f.Folder.CreateSubdirectory("Chosen"); File.WriteAllText(Path.Combine(chosen.CreateSubdirectory("Inner").FullName, "a.txt"), "a");
        var api = new HostApi(f.Host,f.Commands);
        var instance = ((HostInfo)(await api.Call(ApiWire.CallFrame("host.get",new Empty(),null),default)).Value!).Instance;
        async Task<ApiResult> List(string path) => await api.Call(ApiWire.CallFrame("folder.children",new FolderChildren(null,OptionKeys.LocalValue,path),instance),default);
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var top = await List(chosen.FullName); var inner = await List(Path.Join(chosen.FullName,"Inner"));
        static FolderChild[] Rows(ApiResult r) => r.Value is IEnumerable<FolderChild> rows ? rows.ToArray() : [];
        Check.Require(top.Status == ApiResult.Ok && Rows(top) is [{ Name: "Inner", IsFolder: true }] && Rows(inner) is [{ Name: "a.txt", IsFolder: false }],
            "A chosen PC folder was not listed without a pair");
        Check.Require((await List("Chosen")).Status == ApiResult.Invalid, "A relative PC folder was listed without a pair");
        await api.Call("item.rename",new ItemRename("missing",[],Preview:true));
        await Check.Within("the host's gate was free", ct => f.Host.Gate.WaitAsync(ct));
        try {
            var preview = await api.Call("bin.empty",new EmptyBin(true));
            Check.Require(preview.IsOk() && ApiExchange.Optional<PrivateBinSize[]>(preview) is {} bins && bins.All(bin => bin.Bytes >= 0), "No private size without pairs");
        } finally { f.Host.Gate.Release(); }
        var folder = ResourceNames.LogDirectory(f.Folder.FullName);
        Check.Require(!Directory.Exists(folder),"Reads or previews created process history");
        var generation=f.Host.Changes.Generation;
        for(int i=0;i<2;i++) await api.Call("pair.repair",new RepairPair("missing"));
        var lines=RunLogChecks.ProcessLines(f.Folder.FullName);
        Check.Require(lines.Length==2 && lines.All(line=>line.EndsWith(LogLine.Of("Issue","PairRepair","","",ApiResult.Absent),StringComparison.Ordinal)) && f.Host.Changes.Generation==generation,
            "Repeated attempts disappeared, were mirrored or woke a watcher");
    }
    /// <summary>A new pair is stored with its ignore rules, so the run that starts with it already honours them.</summary>
    public static async Task AddKeepsIgnores()
    {
        // The new pair stands still in its first listing, so its removal still waits when the answer is read.
        await using var f = new Fixture(cloud => { var probe = new HostChecks.Probe(cloud); probe.Hold(nameof(IRemoteReader.ListAsync)); return probe; }); await f.Start();
        var pc = f.Folder.CreateSubdirectory("Ignored").FullName; f.Cloud.User.CreateFolder("/Ignored");
        var rule = new IgnoreRule(IgnoreRule.KindName.FileName, "local.txt");
        var raw = new IgnoreRule(IgnoreRule.KindName.FileName, "J\u030C");
        IgnoreRule[] expected = [raw with { Value="j\u030C" },rule];
        var request=new AddPair("Ignored",pc,"/Ignored","account","pc",FolderStateChange.Match,[rule,raw],[new("Local",FolderStateChange.PcOnly),new("Outside",FolderStateChange.NotSynced)]);
        var preview=(FolderStates)(await PairEndpoints.Add(f.Host,request with {Preview=true},default)).Value!;
        Check.Require(preview.Rules.Ignores.SequenceEqual(expected) && preview.Rows[0] is { Outcome: FolderStateOutcome.RemoveDropbox, Counts: FolderStateOutcome.NotKnown } && (await f.Host.List(default)).Count==0,"Draft preview wrote a pair or hid the removal");
        var created=(PairDef)(await PairEndpoints.Add(f.Host,request,default)).Value!;
        Check.Require(created.Rules.Ignores.SequenceEqual(expected) && created.Rules.Exclusions.Select(e=>(e.Path,e.Kept)).SequenceEqual([("Outside",Kept.Both)]) && created.Rules.Removals.SequenceEqual([new PendingRemoval("Local",Side.Remote)]),"The first definition omitted the proposed scope");
        await f.Host.Store!.Pairs.SetPausedAsync([created.Id],true,default);
        var other=f.Folder.CreateSubdirectory("Replacement").FullName;var keep=Path.Combine(pc,"Held.txt");File.WriteAllText(keep,"keep");
        var change=new AcceptRoots(created.Id,"first-sync",Local:other,Rows:[new("Held.txt",FolderStateChange.DropboxOnly)]);
        var api=new HostApi(f.Host,f.Commands); var proposed=ApiExchange.Optional<FolderStates>(await api.Call("pair.acceptRoots",change with {Preview=true}));
        Check.Require(proposed?.Rows.Single() is { Outcome: FolderStateOutcome.RemovePc, Counts: FolderStateOutcome.NotKnown } && f.Host.Store.Pairs.Find(created.Id)!.LocalRoot==pc,"Preview consulted the old mapping or changed its root");
        var changed=ApiExchange.Optional<PairDef>(await api.Call("pair.acceptRoots",change));
        Check.Require(changed is {FirstSyncDone:false} && changed.LocalRoot==other && changed.Rules.Ignores.SequenceEqual(expected) && changed.Rules.Exclusions.Count==0 && changed.Rules.Removals.Single()==new PendingRemoval("Held.txt",Side.Local) && File.ReadAllText(keep)=="keep","Local-only move did not replace the whole scope, or disturbed the old file");

    }
    /// <summary>Both an omitted list and an empty one inherit the same global defaults without storing them as own rules.</summary>
    public static async Task AddDefaultIgnores()
    {
        await using var f = new Fixture(); await f.Start();
        var listed = await f.Add("Pair A"); f.Cloud.User.CreateFolder("/Pair B");
        var added = await new HostApi(f.Host,f.Commands).Call("pair.add",new AddPair("Pair B",f.Folder.CreateSubdirectory("Pair B").FullName,"/Pair B","account",Ignores:[]));
        Check.Require(added.IsOk(),$"Adding a pair with an empty list answered {added.Status} {added.ShownReason()}");
        var printed = await f.Call(0,"ignores","list","--pair",listed.Id);
        Check.Require(Store.SettingsFileChecks.Seven.All(rule => printed.Contains(IgnoreRule.Format(rule),StringComparison.Ordinal)),"The command line does not list the default rules: " + printed);
        await using var reopened = await Db.OpenAsync(f.PathToStore,default);
        var pairs = (await reopened.Pairs.ListAsync(default)).ToDictionary(p => p.Name);
        Check.Require(pairs.Count == 2 && pairs.Values.All(p => p.Rules.Ignores.Count == 0), "An inherited rule became a pair rule");
        Check.Require(pairs.Values.All(p => new PathScope(p).Excludes("desktop.ini", null, false) && new PathScope(p).Hides("a/node_modules/b", null, false)), "A new pair missed inherited rules");
    }
    /// <summary>A preview of adding or moving a pair changes nothing, so no client that waits for a change reloads.</summary>
    public static async Task PairPreviewsWakeNobody()
    {
        await using var f = new Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A");
        var other = f.Folder.CreateSubdirectory("Pair B").FullName;
        var api = new HostApi(f.Host,f.Commands);
        var generation = f.Host.Changes.Generation;
        var add = await api.Call("pair.add",new AddPair("Pair B",other,"/Pair B","account",Preview:true));
        var move = await api.Call("pair.acceptRoots",new AcceptRoots(pair.Id,"first-sync",Local:other,Preview:true));
        Check.Require(add.IsOk() && move.IsOk() && f.Host.Changes.Generation == generation,"A preview of adding or moving a pair announced a change");
    }
    /// <summary>A Dropbox folder whose name Windows refuses becomes a pair's folder under the very name it has in Dropbox.</summary>
    public static async Task DropboxFolderKeepsItsName()
    {
        await using var f = new Fixture(); await f.Start();
        var api = new HostApi(f.Host,f.Commands);
        f.Cloud.User.CreateFolder("/Parent");
        foreach (var name in new[] { "Notes: 2024", "CON", "Plans." }) {
            f.Cloud.User.CreateFolder("/Parent/" + name);
            var added = await api.Call("pair.add",new AddPair("Pair A",f.Folder.CreateSubdirectory(ResourceNames.NewId()).FullName,"//Parent/" + name + "/","account"));
            Check.Require(added.IsOk() && (await f.Host.List(default)).Any(p => p.RemoteRoot == "/Parent/" + name),$"The Dropbox folder {name} answered {added.Status} {added.ShownReason()}");
        }
        foreach (var path in new[] { "/Parent/../Other", "/Parent/.", "/?:.." }) {
            var refused = await api.Call("pair.add",new AddPair("Pair A",f.Folder.FullName,path,"account",Preview:true));
            Check.Require(refused.Status == ApiResult.Invalid,$"The Dropbox path {path} answered {refused.Status}");
        }
    }
    /// <summary>A confirmation of other folders than the pair has now changes nothing and says so in words.</summary>
    public static async Task RootsConfirmedTooLate()
    {
        await using var f = new Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var api = new HostApi(f.Host,f.Commands);
        var late = await api.Call("pair.acceptRoots",new AcceptRoots(pair.Id,"first-sync",ExpectedRoots:pair.Roots! with { RemoteRootId = "id:before" }));
        Check.Require(late is { Status: ApiResult.Refused, Refusal: TextKey.PairChangedDuringRequest } && f.Host.Store!.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Single().Scanned,
            $"Folders confirmed too late answered {late.Status} {late.ShownReason()}");
        Check.Require((await api.Call("pair.acceptRoots",new AcceptRoots(pair.Id,"keep",ExpectedRoots:pair.Roots))).IsOk(),"The folders the pair has were refused");
        foreach (var preview in new[] { true, false }) {
            var ticks = new SetExclusion(pair.Id,[new("Parent",FolderStateChange.NotSynced)],preview,ExpectedRoots:pair.Roots! with { RemoteRootId = "id:before" });
            var saved = await api.Call("pair.setExclusion",ticks);
            Check.Require(saved is { Status: ApiResult.Refused, Refusal: TextKey.PairChangedDuringRequest } && f.Host.Store!.Pairs.Find(pair.Id)!.Rules.Exclusions.Count == 0,
                $"A folder choice for other folders than the pair has, preview {preview}, answered {saved.Status} {saved.ShownReason()}");
        }
    }
    /// <summary>A refusal reaches a client as a display-safe text key: the host's own (an unnamed pair) or a generic one for an unexpected exception,
    /// whose text stays in the diagnostic Reason only. A result without one keeps its old wire shape.</summary>
    public static async Task DisplaySafeRefusals()
    {
        await using var f = new Fixture(); await f.Start();
        var api = new HostApi(f.Host,f.Commands); var pc = f.Folder.CreateSubdirectory("Unnamed"); f.Cloud.User.CreateFolder("/Unnamed");
        var unnamed = await api.Call("pair.add",new AddPair(" ",pc.FullName,"/Unnamed","account"));
        Check.Require(unnamed is { Status: ApiResult.Invalid, Refusal: TextKey.PairNameRequired } && unnamed.ShownReason() == Text.Get(TextKey.PairNameRequired)
            && (f.Host.Store == null || (await f.Host.Store.Pairs.ListAsync(default)).Count == 0), "An unnamed pair was not refused with its text key");
        // The fake Dropbox throws a plain DirectoryNotFoundException for a missing folder: no refusal of the host's own; its tag stays in Reason.
        var failed = await api.Call("pair.add",new AddPair("Named",pc.FullName,"/Nowhere","account"));
        Check.Require(failed is { Status: ApiResult.Failed, Refusal: TextKey.RequestFailed, Reason: not null }
            && failed.ShownReason() == Text.Get(TextKey.RequestFailed), "An unexpected exception did not reply the generic text key");
        Check.Require(!JsonSerializer.Serialize(new ApiResult(ApiResult.Ok),ApiWire.Json).Contains("refusal"), "A result without a refusal changed its wire shape");
    }
    public static async Task FixtureIsolation()
    {
        await using var f = new Fixture(); await f.Start();
        Check.Require(f.TopologyCalls > 0, "The shared fixture's host did not call its noted topology publish instead of the real registry writer");
        try { f.Host.LocalFiles.RootIdentity(f.DriveImageRoot); throw new InvalidOperationException("Fixture admitted its reserved drive-image directory"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.DriveImagesInsidePair) { }
        var pair = await f.Add("Ordinary");
        await f.Call(0, "repair", "--pair", pair.Id);
        Check.Require(SyncRoot.Binding(pair) == null, "Fixture registered a shell root");
    }

    // Holds the store's one writer until Release is set, so that later writes wait behind it.
    private static (TaskCompletionSource Release, Task<int> Ended) HoldWriter(Db db)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (release, db.Write<int>(async _ => { await release.Task; return 0; }, default));
    }

    public static async Task CancelHeldRelease()
    {
        using var pc = new Convergence.PcUser();
        using var stop = new CancellationTokenSource();
        var path = pc.At("fixture.db");
        var db = await Db.OpenAsync(path, default);
        var host = new Server(_ => throw new InvalidOperationException()) { PublishTopology = _ => { } };
        host.Attach(db, null, path, pc.At("logs"), () => { });
        try {
            var pair = LocalFeed.LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("Pair")).FullName) with { Id = ResourceNames.NewId() };
            await db.Pairs.AddAsync(pair, default);
            await host.SetRunnersHeldAsync(true, default);
            await host.Launch(pair, default);
            // The drive type that is not saved yet makes launch wait for the store writer after the release has listed its pairs.
            var (unblock, writer) = HoldWriter(db);
            Task release;
            try { release = host.SetRunnersHeldAsync(false, stop.Token); stop.Cancel(); }
            finally { unblock.SetResult(); await HostWaits.Comes("the held writer ended", writer); }
            try { await HostWaits.Comes("the revoked release ended", release); throw new InvalidOperationException("A revoked release admitted the held pair"); }
            catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
            Check.Require(host.CurrentLog(pair.Id) == null, "The held pair started after release cancellation");
        } finally { await HostWaits.Comes("the host stopped", host.StopAsync(default)); }
    }

    private static async Task CancelRepair(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(); var cloud = new FakeDropbox(clock);
        await using var f = new Fixture(cloud:cloud,databaseName:"fixture.db");
        await f.Start(); var pair = await f.Add("Cancel"); var id = pair.Id;
        var api = new HostApi(f.Host,f.Commands);
        await HostWaits.Idle(f.Host, id);
        cloud.Faults.Add(new(nameof(cloud.ListAsync),0,1,FaultKind.RateLimited));
        var started = api.Call("pair.repair",new RepairPair(id),default);
        await HostWaits.Until("the Repair met its rate limit or ended", () => cloud.Faults.PendingCount == 0 || started.IsCompleted);
        foreach (var light in new[]{true,false}) {
            var row = ApiExchange.Required<PairInfo>(await api.Call("pair.get",new PairId(id,light),ct));
            Check.Require(row.CanCancelRepair && row.Phase == nameof(PairPhase.Repairing), "A client missed the running user scan");
        }
        Check.Require(await FixtureCommand.Run(["cancel-repair","--pair",id],api,TextWriter.Null,TextWriter.Null,ct)==0 &&
            (await HostWaits.Comes("the cancelled Repair answered its client", started)).Status == ApiResult.Cancelled && f.Host.Store!.Pairs.RepairOwed(id)==null &&
            (await api.Call("pair.cancelRepair",new PairId(id),ct)).Status == ApiResult.Stale,
            "Cancel did not settle exactly one request and release its waiter");
    }

    private static async Task RepairAcceptance(CancellationToken ct)
    {
        var attached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var f = new Fixture(cloud => new Loop.PairLoopChecks.Reader(cloud, async (cursor, token) => {
            // Keep the old loop in feed teardown until hold has removed it; it cannot take the press itself.
            if (attached.TrySetResult(true)) await detach.Task.WaitAsync(ct);
            return await cloud.ContinueAsync(cursor, token);
        }), databaseName: "fixture.db");
        await f.Start(); var pair = await f.Add("Pending"); var id = pair.Id; var host = f.Host; var db = host.Store!;
        var api = new HostApi(host, f.Commands);
        await HostWaits.FromPair(host, id, "the pair read its first Dropbox page", attached.Task);
        Check.Require((await api.Call("pair.update",new PairUpdate(id,[],OriginalIgnores:[]),ct)).IsOk() && db.Pairs.RepairOwed(id)==null,
            "An unchanged ignore submission requested a running scan");
        var (release, writer) = HoldWriter(db);
        var press = api.Call(ApiWire.CallFrame("pair.repair", new RepairPair(id), api.instance), default);
        Task hold;
        try {
            Check.Require(!press.IsCompleted && host.Gate.CurrentCount == 0 && db.Pairs.RepairOwed(id) == null, "Press released the host before saving");
            hold = host.SetRunnersHeldAsync(true, default);
            Check.Require(!hold.IsCompleted && host.CurrentLog(id) != null, "Network hold overtook acceptance");
            release.SetResult();
            // The host announces a runner's end, and this one ends only after detach.
            await HostWaits.Until("the network hold took the pair's runner", () => host.CurrentLog(id) == null);
            var stopping = db.Pairs.Find(id)!;
            await host.Rules(stopping, r => r with { NewFilesOnlineOnly = true }, ct);
        } finally { release.TrySetResult(); detach.TrySetResult(); await HostWaits.Comes("the held writer ended", writer); }
        await HostWaits.Comes("the network hold ended", hold); await HostWaits.Comes("the accepted Repair answered its client", press);
        Check.Require(db.Pairs.RepairOwed(id) is { Requested: true, UserOnly: true }, "Replacement could miss the accepted request");
        await host.SetRunnersHeldAsync(false, ct);
        await HostWaits.Idle(host, id);
        Check.Require(host.Progress(id)?.LastRepairEnd != null && db.Pairs.RepairOwed(id) == null, "Replacement did not finish accepted work");
        Check.Require((await api.Call("pair.cancelRepair",new PairId(id),ct)).Status == ApiResult.Stale,
            "Cancel after a completed merge must not start or stop a runner");
        await host.SetRunnersHeldAsync(true, ct);
        Check.Require((await api.Call("pair.repair", new RepairPair(id), ct)).Status == ApiResult.Refused && db.Pairs.RepairOwed(id) == null,
            "Policy refusal saved a request");
        var held = db.Pairs.Find(id)!;
        await host.Rules(held, r => r with { NewFilesOnlineOnly = false }, ct);
        Check.Require(db.Pairs.RepairOwed(id) == null, "A held online-only edit scheduled a scan");
    }

    // The file is already behind the cursor. Only the last release may list it again.
    private static async Task HeldIgnore(bool network, bool paused, bool networkFirst, CancellationToken ct, bool global = false)
    {
        var cloud = new FakeDropbox(TimeProvider.System); var reader = new Loop.PairLoopChecks.Reader(cloud);
        await using var f = new Fixture(_ => reader, cloud, databaseName: "fixture.db");
        var host = f.Host; await host.SetRunnersHeldAsync(true, ct); await f.Start();
        var other = await f.AddPaused("Other");
        var pair = await f.Add("Held"); var id = pair.Id; var db = host.Store!; var api = new HostApi(host, f.Commands);
        var rule = new IgnoreRule(IgnoreRule.KindName.FileName, "hidden.txt"); var path = Path.Combine(pair.LocalRoot, rule.Value);
        var kept = rule with { Value = "kept.txt" }; byte[] bytes = [1, 2];
        foreach (var item in new[] { rule, kept }) cloud.User.Create(pair.RemoteRoot + "/" + item.Value, bytes);
        async Task Update(PairUpdate change) => Check.Require((await api.Call("pair.update", change, ct)).IsOk(), "Held edit failed");
        if (global)
        {
            await Update(new(other.Id, [rule]));
            await f.Call(0, "settings", "ignores", "--rules", string.Join(';', IgnoreRule.Defaults.Append(rule).Select(IgnoreRule.Format)));
        }
        else await Update(new(id, IgnoreRuleDelta: new(rule, true)));
        await Update(new(id, IgnoreRuleDelta: new(kept, true)));
        Check.Require(db.Pairs.RepairOwed(id) == null, "Adding an ignore while held requested a scan");
        await host.SetRunnersHeldAsync(false, ct); await HostWaits.Idle(host, id);
        var lists = reader.Calls[nameof(reader.ListAsync)];
        Check.Require(db.Pairs.Find(id)!.FirstSyncDone && !File.Exists(path) && db.Pairs.RepairOwed(id) == null &&
            await db.Observed.RemoteCursorAsync(id, ct) == cloud.Snapshot(pair.RemoteRoot).Cursor, "Ignore did not cover the initial listing");
        if (network) await host.SetRunnersHeldAsync(true, ct);
        if (paused) await f.Call(0, "pause", "--pair", id);
        if (global) await f.Call(0, "settings", "ignores", "--rules", string.Join(';', IgnoreRule.Defaults.Select(IgnoreRule.Format)));
        else if (!network) {
            await f.Call(0, "ignores", "set", "--pair", id, "--rules", "none");
            await Update(new(id, [kept]));
        }
        else if (paused) await Update(new(id, IgnoreRuleDelta: new(rule, false)));
        else await Update(new(id, [], OriginalIgnores: [rule]));
        if (networkFirst) await host.SetRunnersHeldAsync(false, ct);
        else if (network && paused) await f.Call(0, "resume", "--pair", id);
        await using (var reopened = await Db.OpenAsync(f.PathToStore, ct))
            Check.Require(host.Loop(id) == null && !File.Exists(path) && db.Pairs.RepairOwed(id) is { Requested: true, UserOnly: false } owed &&
                reopened.Pairs.RepairOwed(id) == owed && db.Pairs.RepairOwed(other.Id) == null, "A hold lost or misdirected the request or let the pair run");
        if (!network) {
            Check.Require((await api.Call("pair.setPaused", new SetPaused(true, id, DateTimeOffset.UtcNow), ct)).IsOk(), "Timed pause failed");
            await HostWaits.Until(host, "the pair ran again after its timed pause", () => host.Progress(id) != null);
        }
        else if (networkFirst) await f.Call(0, "resume", "--pair", id);
        else await host.SetRunnersHeldAsync(false, ct);
        await HostWaits.Idle(host, id);
        Check.Require(File.ReadAllBytes(path).SequenceEqual(bytes) && !File.Exists(Path.Combine(pair.LocalRoot, kept.Value)) &&
            db.Pairs.RepairOwed(id) == null && reader.Calls[nameof(reader.ListAsync)] == lists + 1, "Resume did not fetch the unchanged file in one listing");
        await host.SetRunnersHeldAsync(true, ct); await host.SetRunnersHeldAsync(false, ct); await HostWaits.Idle(host, id);
        Check.Require(reader.Calls[nameof(reader.ListAsync)] == lists + 1, "Release without edits repeated the listing");
    }

    private static async Task GlobalIgnores()
    {
        await using var f = new Fixture();
        await f.Start();
        var pair = await f.AddPaused("Paused");
        var db = f.Host.Store!;
        var api = new HostApi(f.Host, f.Commands);
        var rule = new IgnoreRule(IgnoreRule.KindName.FolderName, "cache");
        var both = IgnoreRule.Ordered(IgnoreRule.Defaults.Append(rule));
        Task<ApiResult> Save(IgnoreRule[] ignores, IgnoreRule[]? originalIgnores = null) =>
            api.Call("host.setSettings", new HostSettings(Ignores: ignores, OriginalIgnores: originalIgnores));
        Check.Require((await api.Call("host.setSettings", new HostSettings(OriginalIgnores: []))).Status == ApiResult.Invalid &&
            (await Save([null!])).Status == ApiResult.Invalid && (await Save([rule with { Value = ".." }])).Status == ApiResult.Refused,
            "An incomplete or malformed settings edit was accepted");
        Check.Require((await Save(both)).IsOk() && db.Pairs.RepairOwed(pair.Id) == null &&
            new PathScope(db.Pairs.Find(pair.Id)!).Hides("nested/CACHE/x", null, false), "A global addition missed the paused pair or asked for work");
        await db.Pairs.SetNameAsync(pair.Id, "Renamed", default);
        await db.Pairs.SetPausedAsync([pair.Id], false, default);
        Check.Require(db.Pairs.Find(pair.Id)!.Rules.Ignores.Count == 0, "A rename or pause copied global rules");
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = [rule with { Value = "Cache" }] }, default);
        Check.Require((await Save([.. IgnoreRule.Defaults])).IsOk() && db.Pairs.RepairOwed(pair.Id) == null, "An own rule already covered the removed global rule");
        var first = db.AppSettings.Ignores.ToArray();
        var second = db.AppSettings.Ignores.ToArray();
        Check.Require((await Save(both, first)).IsOk(), "Could not save the global ignore rules with the opened list");
        var merged = await Save([], second);
        Check.Require(merged.IsOk() && ApiExchange.Optional<AppSettings>(merged)?.Ignores.SequenceEqual([rule]) == true &&
            db.AppSettings.Ignores.SequenceEqual([rule]), "The second settings reply did not contain both editors' changes");
        Check.Require((await Save(first)).IsOk(), "Could not restore the opened list");
        var edits = await Task.WhenAll(Save(both, [.. IgnoreRule.Defaults]), Save([], [.. IgnoreRule.Defaults]));
        Check.Require(edits.All(r => r.IsOk()) && (await f.Call(0, "settings", "ignores")).Trim() == IgnoreRule.Format(rule),
            "Concurrent removal of the defaults and addition of a folder did not merge");
        await db.Pairs.SetRepairOwedAsync(pair.Id, () => null, true, default);
        Check.Require((await Save(both)).IsOk(), "Could not prepare a removal");
        Store.SettingsFileChecks.Raw(db, "CREATE TRIGGER refuse BEFORE UPDATE ON settings_save BEGIN SELECT RAISE(ABORT,'refuse'); END");
        Check.Require((await Save([])).Status == ApiResult.Failed && db.Pairs.RepairOwed(pair.Id) == null && db.AppSettings.Ignores.SequenceEqual(both),
            "Failed commit published a request or changed the list");
        Store.SettingsFileChecks.Raw(db, "DROP TRIGGER refuse");
        Check.Require((await Save([])).IsOk(), "A signed-out pair refused a removal");
        await using var reopened = await Db.OpenAsync(f.PathToStore, default);
        Check.Require(reopened.Pairs.RepairOwed(pair.Id) is { Requested: true } && !new PathScope(reopened.Pairs.Find(pair.Id)!).Hides("desktop.ini", null, false),
            "Stopping after save lost a removal or the request");
    }

    // A drive shares one observer. Hold each attachment before its first turn, in the order the pairs start.
    private static Fixture HoldAttachments(Channel<Func<PathScope>> attached) =>
        new(databaseName: "fixture.db", observe: (root, store) =>
            new Loop.PairLoopChecks.JournalFree(Fixture.Observe(root, store), store, _ => { }) {
                Walks = 1,
                Attaching = (read, token) => {
                    Check.Require(attached.Writer.TryWrite(read), "An attachment overtook the preceding pair");
                    return Task.Delay(Timeout.Infinite, token);
                }
            });

    private static async Task RunningIgnores(bool remove, bool overlap, bool fail, CancellationToken ct)
    {
        var attached = Channel.CreateBounded<Func<PathScope>>(1);
        await using var f = HoldAttachments(attached);
        await f.Start();
        var paused = await f.AddPaused("Paused");
        var db = f.Host.Store!;
        var api = new HostApi(f.Host, f.Commands);
        var rule = new IgnoreRule(IgnoreRule.KindName.FileName, "global.txt");
        Task<ApiResult> Save(bool include) => api.Call("host.setSettings",
            new HostSettings(Ignores: include ? [.. IgnoreRule.Defaults, rule] : [.. IgnoreRule.Defaults]), ct);
        if (remove) Check.Require((await Save(true)).IsOk(), "Could not prepare global removal");
        var running = new Dictionary<string, Func<PathScope>>();
        foreach (var name in new[] { "First", "Second" })
        {
            var pair = await f.AddPaused(name);
            if (overlap) await db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = [rule with { Value = "GLOBAL.TXT" }] }, ct);
            await f.Host.Pause(db.Pairs.Find(pair.Id), false, ct);
            running.Add(pair.Id, await HostWaits.FromPair(f.Host, pair.Id, "observer attached", attached.Reader.ReadAsync(ct).AsTask()));
        }
        if (fail) Store.SettingsFileChecks.Raw(db, "CREATE TRIGGER refuse BEFORE UPDATE ON settings_save BEGIN SELECT RAISE(ABORT,'refuse'); END");
        var first = f.Host.Loop(running.Keys.First())!;
        if (overlap) first.RequestRepair(false, nameof(VolumeFeed));
        var pending = await first.SaveRepairAsync(ct);
        if (overlap) Check.Require(pending is { Requested: false }, "The earlier request was not saved");
        var reply = await Save(!remove);
        Check.Require(fail ? reply.Status == ApiResult.Failed : reply.IsOk(), "Unexpected global save result");
        var hidden = fail ? remove : !remove;
        Check.Require(new PathScope(db.Pairs.Find(paused.Id)!).Hides(rule.Value, null, false) == hidden &&
            (db.Pairs.RepairOwed(paused.Id) != null) == (remove && !fail) && f.Host.Loop(paused.Id) == null, "Wrong paused scope or debt");
        foreach (var (id, read) in running)
        {
            var owed = db.Pairs.RepairOwed(id);
            var prior = first == f.Host.Loop(id) ? pending : null;
            Check.Require(read().Hides(rule.Value, null, false) == (hidden || overlap) &&
                (fail || overlap ? owed == prior : owed is { Requested: true, UserOnly: false }) &&
                await f.Host.Loop(id)!.SaveRepairAsync(ct) == owed, "Observer, stored request and live request disagree");
        }
    }

    private static async Task GlobalDuringScan()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        var probe = new HostChecks.Probe(cloud);
        var listing = probe.Hold(nameof(probe.ListAsync));
        await using var f = new Fixture(_ => probe, cloud);
        await f.Start();
        var pair = await f.Add("Scanning");
        await HostWaits.FromPair(f.Host, pair.Id, "the opening listing began", listing.Entered.Task);
        await f.Call(0, "settings", "ignores", "--rules", "FileName:first;FileName:second");
        Check.Require(await f.Host.Loop(pair.Id)!.SaveRepairAsync(default) is { Requested: true }, "The running scan missed its successor");
        listing.Release.TrySetResult();
        await HostWaits.Idle(f.Host, pair.Id);
        Check.Require(probe.Lists == 2 && f.Host.Store!.Pairs.RepairOwed(pair.Id) == null, "Expected exactly one more listing");
    }

    private static async Task RuleEdits(bool running, CancellationToken ct)
    {
        var attached = Channel.CreateBounded<Func<PathScope>>(1);
        await using var f = HoldAttachments(attached);
        await f.Start();
        var pair = await f.AddPaused("Rules");
        var id = pair.Id;
        var db = f.Host.Store!;
        var a = new IgnoreRule(IgnoreRule.KindName.FileName, "alpha");
        var b = a with { Value = "bravo" };
        var c = a with { Value = "charlie" };
        await db.SetAppSettingsAsync(true, null, null, null, ct);
        await db.Pairs.SetRulesAsync(id, r => r with { Ignores = [a,b], Exclusions = [new("kept")], FirstSynced = false }, ct);
        if (running) await f.Host.Pause(db.Pairs.Find(id), false, ct);
        var scope = running ? await HostWaits.FromPair(f.Host, id, "the pair attached its observer", attached.Reader.ReadAsync(ct).AsTask()) : null;
        var trace = new List<SqlKey>();
        var prefixes = new[] { SqlKey.OnePair, SqlKey.SetState, SqlKey.NameNoticesDue, SqlKey.RepairOwed }.ToDictionary(key => key, key => Sql.Get(key).Split('$')[0]);
        await TraceOpened(sql => {
            foreach (var (key, prefix) in prefixes)
                if (sql.StartsWith(prefix, StringComparison.Ordinal)) trace.Add(key);
        }, async () => {
            var api = new HostApi(f.Host, f.Commands);
            Task<ApiResult> Send(PairUpdate change) => api.Call(ApiWire.CallFrame("pair.update", change, api.instance), ct);
            var seed = db.Pairs.Find(id)!;
            await EqualEdits(f, seed, scope, Send, trace, ct);
            var globals = IgnoreRule.Defaults.Select(IgnoreRule.Format);
            await f.Call(0, "settings", "ignores", "--rules", string.Join(';', globals.Append("FileName:ALPHA")));
            Check.Require((await Send(new(id, [b]))).IsOk() && db.Pairs.RepairOwed(id) == null, "Own removal under the inherited rule asked for a scan");
            Check.Require((await Send(new(id, [a, b]))).IsOk() && db.Pairs.RepairOwed(id) == null, "An overlapping addition asked for a scan");
            await f.Call(0, "settings", "ignores", "--rules", string.Join(';', globals));
            Check.Require(db.Pairs.RepairOwed(id) == null, "Removing a redundant global asked for a scan");
            (PairUpdate Change, PairRules Expected)[] edits = [
                (new(id, FixWindowsNames: PairUpdate.On), seed.Rules with { FixWindowsNames = true }),
                (new(id, [c]), seed.Rules with { Ignores = [c] }),
                (new(id, [a,c], OriginalIgnores: [a,b]), seed.Rules with { Ignores = [a,c] }),
                (new(id, IgnoreRuleDelta: new(c,true)), seed.Rules with { Ignores = [a,b,c] }),
                (new(id, IgnoreRuleDelta: new(b,false)), seed.Rules with { Ignores = [a] }),
                (new(id, NewFilesOnlineOnly: true), seed.Rules with { NewFilesOnlineOnly = true })];
            foreach (var (change, expected) in edits)
                foreach (var settle in new[] { true, false })
                    await RuleOverlap(f, seed, change, expected, settle, scope, Send, trace, ct);
            await f.Call(0, "settings", "ignores", "--rules", string.Join(';', globals.Append("FileName:global.txt")));
            if (scope != null)
                Check.Require(scope().Hides("global.txt", null, false) && db.Pairs.RepairOwed(id) is { Requested: true }, "The live observer missed a global edit");
        });
    }

    // The rules the running observer reads its next page with are those saved for the pair.
    private static bool Reads(Func<PathScope> scope, PairDef saved, IEnumerable<IgnoreRule> rules)
    {
        var live = scope();
        return live.Range(PathNames.Key("child")) == saved.Rules.FirstSyncs.SingleOrDefault() && live.Exclusions.SequenceEqual(saved.Rules.Exclusions) &&
            rules.All(rule => live.Hides(rule.Value, null, false) == saved.Rules.Ignores.Contains(rule));
    }

    private static async Task EqualEdits(Fixture f, PairDef pair, Func<PathScope>? scope, Func<PairUpdate, Task<ApiResult>> send,
        List<SqlKey> trace, CancellationToken ct)
    {
        var db = f.Host.Store!; var id = pair.Id; var rules = pair.Rules.Ignores;
        var path = SettingsFile.PathFor(f.PathToStore); var file = LocalStat.Read(path) ?? throw new FileNotFoundException(path); var bytes = File.ReadAllBytes(path);
        PairUpdate[] equal = [new(id, [.. rules]), new(id, [.. rules.Reverse()], OriginalIgnores: [.. rules]),
            new(id, IgnoreRuleDelta: new(rules[0],true)), new(id, IgnoreRuleDelta: new(rules[0] with { Value = "absent" },false)),
            new(id, NewFilesOnlineOnly: false), new(id, FixWindowsNames: PairUpdate.AsApp)];
        Store.SettingsFileChecks.Raw(db, "CREATE TRIGGER reject BEFORE UPDATE OF state_json ON pair BEGIN SELECT RAISE(ABORT,'unexpected write'); END");
        try {
            trace.Clear();
            foreach (var change in equal) {
                var result = await send(change);
                Check.Require(result.IsOk() && PairDef.SameValues(pair, result.Value as PairDef), "Equal edit did not return the current pair");
            }
            await db.Pairs.SetRulesAsync(id, r => r with { Ignores = [.. r.Ignores] }, ct,
                _ => throw new InvalidOperationException("Prepared equal edit"), _ => throw new InvalidOperationException("Published equal edit"));
            Check.Require(trace.Count == equal.Length * 3 + 1 && trace.All(key => key == SqlKey.OnePair) &&
                LocalStat.Read(path) == file && File.ReadAllBytes(path).SequenceEqual(bytes), "Equal edit wrote state, settings or notices, or bypassed the writer");
            Check.Require((await send(new(id, []))).Status == ApiResult.Failed, "Rejected removal succeeded");
            Check.Require((await send(new(id, NewFilesOnlineOnly: true))).Status == ApiResult.Failed, "Change bypassed the rejecting trigger");
        } finally { Store.SettingsFileChecks.Raw(db, "DROP TRIGGER reject"); }
        Check.Require(PairDef.SameValues(pair, db.Pairs.Find(id)) && (scope == null || Reads(scope, pair, rules)) && db.Pairs.RepairOwed(id) == null &&
            (f.Host.Loop(id) is not {} loop || await loop.SaveRepairAsync(ct) == null), "Equal or aborted edit published a scope or request");
    }

    private static async Task RuleOverlap(Fixture f, PairDef seed, PairUpdate change, PairRules expected, bool settle,
        Func<PathScope>? scope, Func<PairUpdate, Task<ApiResult>> send, List<SqlKey> trace, CancellationToken ct)
    {
        var id = seed.Id; var db = f.Host.Store!;
        var range = new FirstSyncRange("", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes, Scanned: settle);
        await db.Pairs.SetRulesAsync(id, _ => seed.Rules with { FirstSyncs = [range], FirstSynced = false }, ct);
        var pausedRemoval = scope == null && seed.Rules.Ignores.Any(rule => !expected.Ignores.Contains(rule));
        if (scope == null) await db.Pairs.SetRepairOwedAsync(id, () => settle ? null : new(false, "prior"), settle, ct);
        var before = db.Pairs.RepairOwed(id);
        var (release, writer) = HoldWriter(db);
        trace.Clear();
        Task progress; Task<bool>? settlement = null; Task<ApiResult> reply;
        try {
            progress = settle ? settlement = db.Pairs.SettleAsync(id, range, ct) : db.Pairs.MarkScannedAsync(id, range, ct);
            reply = send(change);
            Check.Require(!progress.IsCompleted && !reply.IsCompleted && f.Host.Gate.CurrentCount == 0 && trace is [SqlKey.OnePair],
                "The host did not read the old pair while both writes waited");
        } finally { release.TrySetResult(); await HostWaits.Comes("the held writer ended", writer); }
        await HostWaits.Comes("the pair's progress was saved", progress); var result = await HostWaits.Comes("the rule edit answered its client", reply);
        Check.Require((settlement == null || await settlement) && trace.Count(k => k == SqlKey.SetState) == 2 &&
            trace.Count(k => k == SqlKey.RepairOwed) == (pausedRemoval ? 1 : 0) && !trace.Contains(SqlKey.NameNoticesDue) &&
            (pausedRemoval ? trace is [.., SqlKey.SetState, SqlKey.OnePair, SqlKey.RepairOwed, SqlKey.SetState, SqlKey.OnePair]
                : trace is [.., SqlKey.SetState, SqlKey.OnePair, SqlKey.SetState, SqlKey.OnePair]),
            "Expected progress commit, writer read, one edit and reply without resetting names already enabled by the app");
        var saved = seed with { Rules = expected with { FirstSyncs = settle ? [] : [range with { Scanned = true }], FirstSynced = settle } };
        await using var reopened = await Db.OpenAsync(f.PathToStore, ct);
        Check.Require(result.IsOk() && PairDef.SameValues(saved, result.Value as PairDef) && PairDef.SameValues(saved, db.Pairs.Find(id)) &&
            PairDef.SameValues(saved, reopened.Pairs.Find(id)), "A rule edit lost progress, the requested field or an independent setting");
        var owed = db.Pairs.RepairOwed(id);
        Check.Require(owed == reopened.Pairs.RepairOwed(id), "The request did not survive reopen");
        if (pausedRemoval) {
            Check.Require(f.Host.Loop(id) == null && owed is { Requested: true } && (before == null || owed.Cause == before.Cause),
                "Paused removal lost the request, replaced its first cause or started a loop");
            return;
        }
        if (scope == null || change.FixWindowsNames != null || change.NewFilesOnlineOnly != null) {
            Check.Require(owed == before && (scope == null || Reads(scope, saved, seed.Rules.Ignores)), "Store-only edit published work");
            return;
        }
        Check.Require(Reads(scope, saved, seed.Rules.Ignores.Union(expected.Ignores)) &&
            owed is { Requested: true } && (before == null || owed.Cause == before.Cause) && await f.Host.Loop(id)!.SaveRepairAsync(ct) == owed,
            "The running observer or folded request did not match the committed edit");
    }

    private static async Task EndedMemberRules()
    {
        await using var f = new Fixture(cloud => new Loop.PairLoopChecks.Reader(cloud, (_, _) =>
            throw new RemoteReadStoppedException(TextKey.FailRootChanged, "root changed")), databaseName: "fixture.db");
        await f.Start(); var pair = await f.Add("Ended"); var db = f.Host.Store!;
        await HostWaits.Until(f.Host, "the pair stopped at its changed Dropbox folder", () => f.Host.CurrentLog(pair.Id) == null);
        var api = new HostApi(f.Host, f.Commands);
        Check.Require(f.Host.Loop(pair.Id) != null && (await api.Call("pair.update", new PairUpdate(pair.Id, NewFilesOnlineOnly: true))).IsOk() &&
            db.Pairs.Find(pair.Id)!.Rules.NewFilesOnlineOnly && db.Pairs.RepairOwed(pair.Id) == null, "Completed member received a new scan");
    }

    internal const string GoogleBundle = """{"client_id":"marker-client","client_secret":"marker-secret","refresh_token":"marker-refresh"}""";
    internal const string GoogleGrant = """{"access_token":"marker-access","token_type":"Bearer","refresh_token":"marker-refresh","scope":"openid https://www.googleapis.com/auth/drive.readonly"}""";
    internal static Commands GoogleCommands(Fixture f, CredentialStore store, HttpClient http, Action<Uri>? browser = null) =>
        new(f.Folder.FullName, DropboxProviderChecks.BoundApi(http, TimeProvider.System), store, new SignInChecks.FakeAuthorizer("other")) {
            Google = new(http, browser ?? (_ => throw new InvalidOperationException())) };

    private static async Task GoogleAdmission(CancellationToken ct)
    {
        await using var f = new Fixture(); await f.Start();
        using var log = LogFiles.OpenApp(f.Folder.FullName);
        var file = Path.Combine(f.Folder.FullName, "marker-file.json");
        await File.WriteAllTextAsync(file, """{"installed":{"client_id":"marker-client","client_secret":"marker-secret"}}""", ct);
        var id = Connections.CreateGoogleId("first"); var store = new CredentialStoreChecks.Vault().Store();
        var flow = "deny"; var grant = GoogleGrant; var subject = "first"; var requests = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            requests++;
            if (flow == "lost") throw new HttpRequestException("marker-error");
            if (flow == "race" && request.Method == HttpMethod.Post) store.SaveGoogle(id, GoogleBundle);
            return DropboxProviderChecks.Json(request.RequestUri!.AbsolutePath switch {
                "/token" => grant, "/v1/userinfo" => JsonSerializer.Serialize(new { sub = subject }),
                "/drive/v3/files/root" => flow == "root" ? "{}" : DriveApiChecks.Root,
                "/drive/v3/about" => """{"user":{"displayName":"Account A"}}""", _ => throw new InvalidOperationException() });
        }));
        Task<string>? receipt = null;
        void Browser(Uri uri) {
            var query = SignInChecks.Query(uri); var redirect = new Uri(query["redirect_uri"]);
            var answer = flow == "deny" ? "error=access_denied" : "code=marker-code";
            receipt = SignInChecks.SendAsync(redirect.Port, $"GET {redirect.AbsolutePath}?{answer}&state={query["state"]} HTTP/1.1\r\nHost: localhost\r\n\r\n");
        }
        await Replaced(f, file, http, store, ct);
        var commands = GoogleCommands(f, store, http, Browser);
        async Task<ApiResult> Connect(string? account = null) {
            receipt = null;
            var result = await new HostApi(f.Host, commands).Call("account.connect", new ConnectAccount(Connections.GoogleService, account == null ? file : null, account), ct);
            if (receipt != null) await receipt;
            Check.Require(!JsonSerializer.Serialize(result).Contains("marker-"), "Private sign-in data reached the reply");
            return result;
        }
        Check.Require(await Connect() is { Status: ApiResult.Failed, Refusal: TextKey.GoogleSignInFailed } && requests == 0, "Denial reached Google");
        flow = "lost"; Check.Require((await Connect()).Status == ApiResult.Unknown && requests == 1, "Lost exchange was retried or treated as certain");
        flow = "grant";
        foreach (var invalid in new[] { GoogleGrant.Replace("openid https://www.googleapis.com/auth/drive.readonly", "openid"), GoogleGrant.Replace("marker-refresh", "") }) {
            grant = invalid;
            Check.Require(await Connect() is { Status: ApiResult.Refused, Refusal: TextKey.GoogleAccessRefused }, "Unproven grant admitted");
        }
        flow = "root"; grant = GoogleGrant;
        Check.Require(await Connect() is { Status: ApiResult.Refused, Refusal: TextKey.FolderUnavailable } && store.ObserveGoogle(id) == null &&
            commands.Connections.Read(commands.ProductRoot).Count == 0, "Saved before proof of root access");
        flow = "grant";
        Check.Require(ApiExchange.Required<AccountId>(await Connect()).Id == id && commands.Connections.ReadAccounts(commands.ProductRoot)[id] == "Account A",
            "Google admission did not publish the proved identity");
        var before = store.ObserveGoogle(id); File.Delete(file); await f.Restart(); commands = GoogleCommands(f, store, http, Browser);
        subject = "other";
        var mismatch = await Connect(id);
        Check.Require(mismatch is { Status: ApiResult.Refused, Refusal: TextKey.GoogleAccountMismatch } &&
            mismatch.ShownReason() == "Sign in with the same Google account." && store.ObserveGoogle(id) == before &&
            store.ObserveGoogle(Connections.CreateGoogleId(subject)) == null && commands.Connections.Read(commands.ProductRoot).Single() == id,
            "A different account replaced the original or was not refused by the host");
        subject = "first"; flow = "race";
        Check.Require((await Connect(id)).Status == ApiResult.Stale && store.ObserveGoogle(id)?.Stamp == before?.Stamp + 1, "Stale reconnect overwrote a change");
        flow = "grant"; Check.Require(ApiExchange.Required<AccountId>(await Connect(id)).Id == id, "Reconnect required the file after restart");
        await BackupChecks.GooglePrivacy(f, commands, ct);
        await FailedPublication(f, http, Browser, id, ct);
        await receipt!;
    }

    private static async Task Replaced(Fixture f, string file, HttpClient http, CredentialStore store, CancellationToken ct)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = GoogleCommands(f, store, http, _ => opened.TrySetResult());
        var api = new HostApi(f.Host, commands); var input = new ConnectAccount(Connections.GoogleService, file);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = api.Call("account.connect", input, cancel.Token);
        await opened.Task.WaitAsync(ct); cancel.Cancel();
        try { await pending; throw new InvalidOperationException("Cancelled sign-in completed"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending = api.Call("account.connect", input, ct); await opened.Task.WaitAsync(ct);
        var replacement = new HostApi(f.Host, new Commands(f.Folder.FullName, commands.Api, store, new PortableCompositionChecks.NoSignIn()));
        Check.Require((await replacement.Call("account.connect", new Empty(), ct)).Status == ApiResult.Failed, "Unexpected Dropbox grant");
        Check.Require(await pending is { Status: ApiResult.Failed, Refusal: TextKey.GoogleSignInCancelled } &&
            commands.Connections.Read(commands.ProductRoot).Count == 0, "Dropbox did not replace the pending Google attempt");
        opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var dropbox = new Commands(f.Folder.FullName, commands.Api, store, new SignInCallback(_ => opened.TrySetResult()));
        pending = new HostApi(f.Host, dropbox).Call("account.connect", new Empty(), ct); await opened.Task.WaitAsync(ct);
        Check.Require(await api.Call("account.connect", input with { ClientFile = file + ".missing" }, ct) is { Refusal: TextKey.GoogleClientInvalid } &&
            (await pending).Refusal == TextKey.SignInReplaced, "Google did not replace the pending Dropbox attempt");
    }

    private static async Task FailedPublication(Fixture f, HttpClient http, Action<Uri> browser, string id, CancellationToken ct)
    {
        var blocked = f.Folder.CreateSubdirectory("blocked").FullName;
        var store = new CredentialStoreChecks.Vault().Store(); var commands = GoogleCommands(f, store, http, browser);
        var file = Path.Combine(blocked, "client.json");
        await File.WriteAllTextAsync(file, """{"installed":{"client_id":"marker-client","client_secret":"marker-secret"}}""", ct);
        var isolated = new Commands(blocked, commands.Api, store) { Google = commands.Google };
        File.WriteAllText(Path.Combine(blocked, "state"), "blocked");
        var reply = await new HostApi(f.Host, isolated).Call("account.connect", new ConnectAccount(Connections.GoogleService, file), ct);
        Check.Require(reply is { Status: ApiResult.Partial, Refusal: TextKey.AccountChangeStale } && store.ObserveGoogle(id) != null,
            "A failed membership publication was reported as a connected account");
    }

    private static async Task GoogleFoldersOnly()
    {
        using var pc = new Convergence.PcUser();
        var root = pc.Root; var google = Connections.CreateGoogleId("fixture-one");
        int calls = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) => { calls++; throw new InvalidOperationException(); }));
        var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), new CredentialStoreChecks.Vault().Store());
        commands.Connections.SetConnected(root, ref root, google, true);
        var host = new Server(id => commands.ProviderFor(id, default), Convergence.PcUser.Device(), Fixture.Observe) {
            PublishTopology = _ => { }, EligibleRoot = (_, _) => false
        };
        var path = pc.At(ResourceNames.DatabaseFile);
        host.Attach(null, null, path, pc.At(ResourceNames.LogsFolder), () => { });
        try {
            await host.StartAsync(default);
            var api = new HostApi(host, commands);
            var db = await host.OpenStore(default);
            var pair = LocalFeed.LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("Existing")).FullName) with {
                Id = ResourceNames.NewId(), ConnectionId = Connections.CreateConnectionId("fixture-one"), Rules = new([], [], Paused: true) { GlobalIgnores = IgnoreRule.Defaults }
            };
            await db.Pairs.AddAsync(pair, default);
            var saved = File.ReadAllBytes(SettingsFile.PathFor(path)); var generation = host.Changes.Generation;
            var add = new AddPair("Other", Directory.CreateDirectory(pc.At("Other")).FullName, "/Other", google);
            var move = new AcceptRoots(pair.Id, "first-sync", Account: google, Remote: "/Other");
            Check.Require((await Send(api, "pair.add", add with { Preview = true }, api.instance)).IsOk() &&
                (await Send(api, "pair.acceptRoots", move with { Preview = true }, api.instance)).IsOk(), "A pair preview required a provider");
            await GoogleFileRequests(api, google, add, move, pc.At("missing.json"));
            // Only a program that opens Google Drive for pairs says so; another one sends the answer without that field.
            foreach (var offered in new[] { false, true }) {
                host.Providers.DrivesFor = offered ? _ => throw new InvalidOperationException() : null;
                var account = System.Text.Json.JsonSerializer.SerializeToElement((await api.Call("account.list", new AccountList())).Value, ApiWire.Json)[0];
                Check.Require(account.TryGetProperty("pairs", out var pairs) == offered && (!offered || pairs.GetBoolean()), "The account list told the wrong use of a Google Drive account");
            }
            host.Providers.DrivesFor = null;
            foreach (var request in new[] { new DeviceList(), new DeviceList(google) }) {
                var listed = await api.Call("device.list", request);
                Check.Require(listed.IsOk() && ApiExchange.Required<DeviceInfo[]>(listed).Length == 0, "Google made the device list incomplete");
            }
            var device = ResourceNames.NewId();
            var page = new ActivityRequest(ActivityRead.Open, new(DateTime.Today, DateTime.Today.AddDays(1), ActivityFilter.AllActivity, "", [], []), google, Device: device);
            Check.Require(await api.Call("device.follow", new DeviceFollow(google, device, DateTime.Today, Once: true)) is { Status: ApiResult.Absent, Refusal: TextKey.AccountMissing } &&
                await api.Call("activity.page", page) is { Status: ApiResult.Absent, Refusal: TextKey.AccountMissing }, "Google admitted a device history request");
            Check.Require(calls == 0 && host.Changes.Generation == generation && PairDef.SameValues(pair, (await host.List(default)).Single()) &&
                File.ReadAllBytes(SettingsFile.PathFor(path)).SequenceEqual(saved), "A refused request contacted Dropbox or changed a pair");
        } finally { await host.StopAsync(default); }
    }

    private static async Task GoogleFileRequests(HostApi api, string google, AddPair add, AcceptRoots move, string missing)
    {
        // Opening the missing argument or upload source first would give a file error, not the account refusal.
        (string Method, object Input)[] requests = [
            ("pair.add", add), ("pair.acceptRoots", move), ("pair.add", add with { Remote = "/", RemoteRootId = "folder" }),
            ("pair.acceptRoots", move with { Remote = "/", RemoteRootId = "folder" }), ("item.stat", new ItemStat(google, Path: "doc")),
            ("folder.children", new FolderChildren(null, null, "", Paged: true, Account: google)),
            ("item.search", new ItemSearch(google, "", "doc")), ("folder.create", new CreateFolder(google, "", "Child")),
            ("item.move", new ItemMove(google, [new(new("doc", "id:doc"), new("folder", "id:folder"), "doc")])),
            ("item.link", new ItemLink(google, ["doc"])), ("item.restore", new ItemRestore(google, [new("doc", "rev")])),
            ("item.revisions", new ItemRevisions(google, "doc")), ("item.preview", new ItemPreview(google, "doc.pdf")),
            ("item.thumbnails", new ItemThumbnails(google, ["doc.png"], ThumbnailSize.List)),
            ("folder.changes", new FolderChanges(google, "cursor")),
            ("item.upload", new ItemUpload(google, [new(missing, "doc")])),
            ("item.download", new ItemDownload(google, [new("doc", null)], Path.GetDirectoryName(missing)!)),
            ("item.delete", new ItemDelete(google, [new("doc", "id:doc")])),
            ("dropbox.api", new DropboxCall(google, DropboxProtocol.GetMetadata, true, "@" + missing)),
            ("dropbox.api", new DropboxCall(google, DropboxProtocol.Upload, false, In: missing))];
        foreach (var (method, input) in requests) {
            var result = await Send(api, method, input, api.instance, _ => throw new InvalidOperationException("Unexpected output"));
            Check.Require(result is { Status: ApiResult.Refused, Refusal: TextKey.GoogleFoldersOnly }, $"{method} answered {result}");
        }
    }

    private static async Task RefusedCatalog()
    {
        await using var f = new Fixture(); await f.Start();
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var api = new HostApi(f.Host,f.Commands);
        using var catalog = EmbeddedJson.Load(typeof(Text).Assembly,ResourceNames.Cli);
        var expected = new List<string>();
        foreach (var row in catalog.RootElement.GetProperty("operations").EnumerateArray()) {
            var method = row.GetProperty("method").GetString()!;
            var answer = await api.Call(ApiWire.CallFrame(method,new Empty(),"stale"),default);
            Check.Require(answer.Status == ApiResult.Stale,"Stale catalog request ran");
            if (CliCatalogResource.ChangesState(row.GetProperty("kind").GetString())) expected.Add(row.GetProperty("key").GetString()!);
        }
        await api.Call(ApiWire.CallFrame("pair.add",new AddPair("Pair A","local","/Folder","account",Preview:true),"stale"),default);
        Check.Require(RunLogChecks.ProcessLines(f.Folder.FullName).Select(line=>line.Split('\t')[2]).SequenceEqual(expected),"Missing act or extra read/watch/preview refusal");
    }

    private static async Task BrokenUploadDelivery()
    {
        await using var f = new Fixture(); await f.Start();
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var (api,_,account) = f.Connected(f.Commands.Api);
        var source = f.Folder.CreateSubdirectory("source");
        foreach (var leaf in new[]{"a","b"}) File.WriteAllText(Path.Combine(source.FullName,leaf),leaf);
        var upload = new ItemUpload(account,[new(source.FullName,"folder"),new(source.FullName,"unsent")]);
        int calls=0;
        await api.Call(ApiWire.CallFrame("item.upload",upload,api.instance),default,_=>++calls==1 ? Task.CompletedTask : throw new IOException());
        var lines = RunLogChecks.ProcessLines(f.Folder.FullName);
        Check.Require(calls==2 && lines.Count(line=>line.Contains("\tItemUpload\tfolder/",StringComparison.Ordinal))==2 &&
            lines.All(line=>!line.Contains(source.FullName) && !line.Contains("unsent")) && lines.Last().EndsWith("\tunknown",StringComparison.Ordinal) &&
            (await f.Cloud.ReadOneAsync("/unsent",default)).Facts==null,"A broken send lost settled rows, exposed source, reported success or submitted another group");
    }

    // Beside a single file the answer says a failure of .NET or Windows in our words, as every other call does; its text stays in the log.
    private static async Task SingleFileFailures()
    {
        await using var f = new Fixture(accountFiles: new FailingLinks()); await f.Start();
        var root = f.Folder.FullName;
        using var app = LogFiles.OpenApp(root);
        var (api,_,account) = f.Connected(f.Commands.Api);
        async Task<string?[]> Reasons(string method,object input) {
            var rows = new List<ItemOutcome>();
            await api.Call(ApiWire.CallFrame(method,input,api.instance),default,row => { rows.Add((ItemOutcome)row!); return Task.CompletedTask; });
            Check.Require(rows.All(row => row.Status == ApiResult.Failed),"A failed file changed its status");
            return [.. rows.Select(row => row.Reason)];
        }
        var busy = Path.Combine(root,"busy.txt"); File.WriteAllText(busy,"busy");
        using var held = File.Open(busy,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        var ours = Text.Get(TextKey.RequestFailed);
        var links = await Reasons("item.link",new ItemLink(account,["net","own"]));
        var uploads = await Reasons("item.upload",new ItemUpload(account,[new(busy,"busy.txt"),new(Path.Combine(root,"missing.txt"),"missing.txt"),new(Path.Combine(root,"missing","file"),"file")]));
        var downloads = await Reasons("item.download",new ItemDownload(account,[new("missing",null)],root));
        var folder = (await api.Call("folder.create",new CreateLocalFolder(Path.Combine(root,"missing"),"Draft"))).ShownReason();
        string Said(string what,params string?[] reasons) => what + ": " + string.Join(" | ",reasons);
        // A read that fails after the file was opened, a refusal by Dropbox and a folder Dropbox does not pack.
        var part = Path.Combine(root,"part.txt"); File.WriteAllText(part,"part");
        using var region = File.Open(part,FileMode.Open,FileAccess.Read,FileShare.Read); region.Lock(0,1);
        var free = Path.Combine(root,"free.txt"); File.WriteAllText(free,"free");
        f.Cloud.User.Create("/taken",[1]); f.Cloud.User.CreateFolder("/Album");
        var refused = await Reasons("item.upload",new ItemUpload(account,[new(part,"part.txt"),new(free,"taken/free.txt")]));
        var packed = await Reasons("item.download",new ItemDownload(account,[new("Album",null)],root));
        string[] said = [Said("link",links),Said("upload",uploads),Said("download",downloads),Said("new folder",folder),Said("refused upload",refused),Said("folder download",packed)];
        string[] expected = [Said("link",ours,Text.Get(TextKey.FailRemoteUnreadable)),Said("upload",ours,ours,ours),Said("download",ours),Said("new folder",ours),
            Said("refused upload",ours,Text.Get(TextKey.DropboxRefused,(TextArg.Path,free),(TextArg.Message,"")).TrimEnd()),Said("folder download",Text.Get(TextKey.FilesZipRefused))];
        Check.Require(said.SequenceEqual(expected),"Not in our words: " + string.Join("; ",said.Except(expected)));
        // A pair removed with Download while a file cannot be fetched: the walk names the file, the removal the folder.
        const string cause = "The cloud operation was unsuccessful";
        var walk = Caught(() => new InvalidDataException(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,"file"),(TextArg.Message,cause)),new IOException(cause)));
        var removal = HostDispatch.Failed(Caught(() => new ItemFailedException("folder",TextKey.DownloadIncomplete,walk)));
        Check.Require(removal is { Status: ApiResult.Failed, Refusal: TextKey.RequestFailed } && removal.Reason == ours,"The removal said a technical text: " + removal.Reason);
        var named = HostDispatch.Failed(Caught(() => new ItemFailedException("folder",TextKey.DownloadHashMismatch,null)));
        Check.Require(named is { Status: ApiResult.Failed, Refusal: null } && named.Reason == Text.Get(TextKey.DownloadHashMismatch,(TextArg.Path,"folder")),"Our own sentence was replaced: " + named.Reason);
        var lines = RunLogChecks.ProcessLines(f.Folder.FullName);
        foreach (var text in new[] { cause,named.Reason!,FailingLinks.Raw,new System.ComponentModel.Win32Exception(32).Message,new System.ComponentModel.Win32Exception(33).Message,"path/conflict/file_ancestor",FailingLinks.Zip }) // winerror.h ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
            Check.Require(lines.Any(line => line.Contains(text,StringComparison.Ordinal)),"The log lost: " + text);
        // An upload whose answer was lost stays unknown, in our words, although its file was read to the end.
        f.Cloud.Faults.Add(new(nameof(IRemoteWriter.UploadAsync),0,1,FaultKind.LostAfterWrite));
        var unknown = new List<ItemOutcome>();
        await api.Call(ApiWire.CallFrame("item.upload",new ItemUpload(account,[new(free,"lost.txt")]),api.instance),default,row => { unknown.Add((ItemOutcome)row!); return Task.CompletedTask; });
        Check.Require(unknown is [{ Status: ApiResult.Unknown, Reason: {} doubt }] && doubt == ours,"A lost answer was not left unknown in our words: " + unknown.SingleOrDefault());
    }

    private static Exception Caught(Func<Exception> make)
    {
        try { throw make(); }
        catch (Exception e) { return e; }
    }

    // A refused command says a technical text in our general sentence, also when a sentence of ours holds it.
    private static void TechnicalCauses()
    {
        static ApiResult Failed(Func<Exception> make) => HostDispatch.Failed(Caught(make));
        var cause = new IOException(FailingLinks.Zip);
        var held = Failed(() => new InvalidDataException(Text.Get(TextKey.ReadLocalFailed, (TextArg.Path, "folder"), (TextArg.Message, cause.Message)), cause));
        Check.Require(held is { Status: ApiResult.Refused, Refusal: TextKey.RequestFailed } && held.Reason == Text.Get(TextKey.RequestFailed), "A technical cause reached the client: " + held.Reason);
        var own = Text.Get(TextKey.ReadLocalFailed, (TextArg.Path, "folder"), (TextArg.Message, Text.Get(TextKey.FailLocalNoSpace)));
        var kept = Failed(() => new InvalidDataException(own, new IOException(Text.Get(TextKey.FailLocalNoSpace))));
        Check.Require(kept is { Status: ApiResult.Refused, Refusal: null } && kept.Reason == own, "A cause in our own words was replaced: " + kept.Reason);
    }

    private sealed class FailingLinks : IAccountFiles
    {
        internal static readonly string Raw = Failure();
        private static string Failure() { try { Convert.FromBase64String("!"); return ""; } catch (FormatException e) { return e.Message; } }
        public Task<(string? Link,WriteResult? Failure)> Link(string path,CancellationToken ct) {
            if (path == "/own") throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);
            Convert.FromBase64String("!"); return null!;
        }
        public (IRemoteReader Reader,IRemoteWriter Writer) ForHome() => throw new NotSupportedException();
        public int DeleteMaximum => 1;
        public int RelocateMaximum(bool copy) => 1;
        public string? DestinationNamespace(string path,string id) => null;
        public Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves,bool copy,CancellationToken ct,Func<CancellationToken,Task<bool>>? confirm=null) => throw new NotSupportedException();
        public Task<RevisionList> Revisions(string path,CancellationToken ct) => throw new NotSupportedException();
        public Task<WriteResult> Restore(string path,string? rev,CancellationToken ct) => throw new NotSupportedException();
        internal const string Zip = "Route files/download_zip; HTTP 409";
        public Task<(Stream Body,long? Size)> Content(string path,bool zip,CancellationToken ct) => throw new HttpRequestException(Zip);
        public Task<string> VideoLink(string path,CancellationToken ct) => throw new NotSupportedException();
    }

    private static async Task DriveTypes()
    {
        await using var f = new Fixture(); await f.Start();
        var first = await f.AddPaused("First"); var second = await f.AddPaused("Second");
        var actual = new DriveInfo(Path.GetPathRoot(first.LocalRoot)!).DriveType;
        Check.Require(first.LocalDriveType == actual && second.LocalDriveType == actual, "Add did not store the sampled drive");
        Store.SettingsFileChecks.Raw(f.Host.Store!, "UPDATE pair SET local_drive_type=NULL; CREATE TRIGGER refuse BEFORE UPDATE OF local_drive_type ON pair WHEN OLD.id='" + first.Id + "' BEGIN SELECT RAISE(ABORT,'refused'); END");
        await f.Restart();
        Check.Require(f.Host.Store!.Pairs.Find(first.Id)!.LocalDriveType == null && f.Host.Store.Pairs.Find(second.Id)!.LocalDriveType == actual,
            "A failed metadata write prevented launch of another paused pair or published an uncommitted type");
        Store.SettingsFileChecks.Raw(f.Host.Store!, "DROP TRIGGER refuse");
        var away = first.LocalRoot + ".away"; Directory.Move(first.LocalRoot, away);
        await f.Restart();
        Check.Require(f.Host.Store!.Pairs.Find(first.Id)!.LocalDriveType == null, "A missing drive was classified");
        Directory.CreateDirectory(first.LocalRoot);
        await f.Restart();
        Check.Require(f.Host.Store!.Pairs.Find(first.Id)!.LocalDriveType == null, "A different folder at the same path seeded the pairing");
        Directory.Delete(first.LocalRoot); Directory.Move(away, first.LocalRoot);
        await f.Restart();
        Check.Require(f.Host.Store!.Pairs.Find(first.Id)!.LocalDriveType == actual, "A returning paused root did not seed");
        Store.SettingsFileChecks.Raw(f.Host.Store!, $"UPDATE pair SET local_drive_type=NULL WHERE id='{first.Id}'");
        await f.Host.Pause(f.Host.Store.Pairs.Find(first.Id), false, default);
        Check.Require(f.Host.Store.Pairs.Find(first.Id)!.LocalDriveType == actual, "A resumed pair started without its drive type");
    }

    private static async Task IndexedHistory(string id) {
        await using var f=new Fixture(databaseName:"activity-fixture.db");await f.Start();
        var pair=await f.AddPaused("Pair A",id:id);
        Directory.CreateDirectory(f.LogFolder);
        var log=ResourceNames.NewId();var path=new LogFiles().Resolve(f.LogFolder,pair.Id,log)!;
        var at=new DateTimeOffset(DateTime.Today).AddHours(1);
        var line=at.ToString("O")+LogLine.FieldSeparator+LogLine.Effect("Upload","folder/café.txt","","Remote",1);
        await File.WriteAllLinesAsync(path,Enumerable.Repeat(line,f.Host.Settings.StoragePageSize*2));
        var request=new ActivityRequest(ActivityRead.Open,new(DateTime.Today,DateTime.Today.AddDays(1),ActivityFilter.FileChanges,"cafe\u0301",[],[]),Pair:pair.Id);
        async Task<ActivityPage> Page(ActivityRequest input) {
            var reply=await new HostApi(f.Host,f.Commands).Call("activity.page",input);
            Check.Require(reply.IsOk(),reply.Status);return ApiExchange.Optional<ActivityPage>(reply)!;
        }
        var first=await Page(request);
        Check.Require(first.Rows.Length==f.Host.Settings.StoragePageSize && first.OlderAvailable,"first page did not fill");
        var copy=path+ResourceNames.ActivitySuffix;
        await HostWaits.Until("the log was copied for the Activity page",()=>f.Host.Index!.Available(path));
        var next=await Page(first.Next);
        Check.Require(!next.OlderAvailable && next.Rows.Length==first.Rows.Length && next.Rows[0].Line.RecordEnd==first.Rows[^1].Line.RecordStart,
            "crossing into indexed history lost or repeated a record");
        await f.Restart();
        Check.Require(File.Exists(copy) && JsonSerializer.Serialize(await Page(request),ApiWire.Json)==JsonSerializer.Serialize(first,ApiWire.Json),
            "restart changed Activity keys or continuation");
        Check.Require((await new HostApi(f.Host,f.Commands).Call("pair.update",new PairUpdate(pair.Id,Name:"Renamed"))).IsOk(),"rename failed");
        var renamed=await Page(request with { Query=request.Query with { Search="Renamed" }});
        Check.Require(renamed.Rows.Length==first.Rows.Length && renamed.Rows.All(x=>x.PairName=="Renamed") &&
            (await Page(request with { Query=request.Query with { Search="Pair A" }})).Rows.Length==0,"cached pair name survived rename");
    }

    private static async Task FailingBin()
    {
        await using var failing = new Fixture(wrapLocal: _ => new PortableNames { EmptyBin = (_,_,_,ct) => throw new NotSupportedException() });
        await failing.Start();
        var api = new HostApi(failing.Host,failing.Commands);
        Check.Require((await api.Call("bin.empty",new EmptyBin(true))).Status == ApiResult.Ok &&
            (await api.Call("bin.empty",new EmptyBin(false))).Status == ApiResult.Failed,
            "A failing supported bin action is not an absent capability");
    }

    private static Task<ApiResult> Send(HostApi api, string method, object input, string? instance = null, Func<object?,Task>? progress = null) =>
        api.Call(ApiWire.CallFrame(method,input,instance),default,progress);

    /// <summary>One host from its first answer without a store, through its first pair, to its stop.</summary>
    private static async Task FreshHost()
    {
        await using var fresh = new Fixture(wrapLocal: files => new PortableNames(files));
        await fresh.Start();
        var api = new HostApi(fresh.Host,fresh.Commands);
        var hello = (HostInfo)(await Send(api,"host.get",new {})).Value!;
        Check.Require(hello.State == "ready" && hello.Methods.Contains("run.lines"),"Missing authenticated discovery facts");
        await EmptyActivity(fresh, api, hello);
        await UnsupportedBin(fresh, api, hello);
        await StaleAndInvalidCalls(fresh, api, hello);
        await FirstPair(fresh, api, hello);
        await fresh.Call(0, "host", "stop"); Check.Require(fresh.Stopping, "Stop did not cancel intake");
    }

    private static async Task EmptyActivity(Fixture fresh, HostApi api, HostInfo hello)
    {
        var activity = new ActivityRequest(ActivityRead.Open,new(DateTime.Today,DateTime.Today.AddDays(1),ActivityFilter.FileChanges,"",[],[]));
        var direct = await api.Call("activity.page",activity);
        var framed = await api.Call(ApiWire.CallFrame("activity.page",activity,hello.Instance),default);
        Check.Require(hello.Methods.Contains("activity.page") && direct.IsOk() && framed.IsOk() &&
            ApiExchange.Optional<ActivityPage>(direct) is { Rows.Length: 0, OlderAvailable: false } &&
            JsonElement.DeepEquals((JsonElement)direct.Value!,JsonSerializer.SerializeToElement(framed.Value,ApiWire.Json)) &&
            !File.Exists(fresh.PathToStore),$"empty Activity frame mismatch or store created: {direct.Status}, {framed.Status}, {direct.Reason}, {framed.Reason}");
        var json = JsonSerializer.Serialize(activity,ApiWire.Json);
        var duplicate = json.Replace("\"search\":\"\"","\"search\":\"duplicate\",\"search\":\"\"");
        using var malformed = JsonDocument.Parse(duplicate);
        Check.Require((await api.Call(ApiWire.CallFrame("activity.page",malformed.RootElement,hello.Instance),default)).Status == ApiResult.Invalid,
            "duplicate nested Activity field accepted");
        var oversized = activity with { Query = activity.Query with { Search = new string('x',PipeFrame.MaximumPayload) } };
        Check.Require((await api.Call("activity.page",oversized)).Status == ApiResult.Invalid &&
            (await api.Call(ApiWire.CallFrame("activity.page",oversized,hello.Instance),default)).Status == ApiResult.Invalid,"oversized Activity frame accepted");
    }

    private static async Task UnsupportedBin(Fixture fresh, HostApi api, HostInfo hello)
    {
        Check.Require(!(await fresh.Call(1,"bin","empty")).Contains("--confirm",StringComparison.Ordinal), "Bin preview offered a confirmation this platform refuses");
        Check.Require((await Send(api,"bin.empty",new {preview=true},hello.Instance)).Status == ApiResult.Unsupported, "Bin preview succeeded where emptying is unsupported");
        Check.Require((await Send(api,"bin.empty",new {},hello.Instance)).Status == ApiResult.Invalid &&
            (await Send(api,"bin.empty",new {preview=false},hello.Instance)).Status == ApiResult.Unsupported &&
            fresh.Host.Changes.Generation == hello.Generation, "An unsupported or unconfirmed bin action changed state");
    }

    private static async Task StaleAndInvalidCalls(Fixture fresh, HostApi api, HostInfo hello)
    {
        var ended = await HostWaits.Comes("an ended log answered its watch",fresh.Host.Changes.Watch(new(hello.Generation,"pair","old-log",0),default));
        Check.Require(!ended.Available && ended.Position == null,"Ended log still supplied a position");
        var recovering = await HostWaits.Comes("an ended log answered a recovering watch",fresh.Host.Changes.Watch(new(ended.Generation,"pair","old-log",ended.Position),default));
        Check.Require(recovering.Available && recovering.Position == null && recovering.Fault == ended.Fault,"Ended log kept a recovering watch waiting");
        await Check.Within("the host's gate was free", ct => fresh.Host.Gate.WaitAsync(ct));
        try { Check.Require((await Send(api,"pair.list",new {},hello.Instance)).Status == "ok","Read required mutation gate"); }
        finally { fresh.Host.Gate.Release(); }
        Check.Require((await Send(api,"pair.setPaused",new {paused=true},"old")).Status == "stale","Stale act took effect");
        Check.Require((await Send(api,"pair.setPaused",new {},hello.Instance)).Status == "invalid" &&
            (await Send(api,"pair.setPaused",new {paused=true,other=true},hello.Instance)).Status == "invalid","Invalid act took effect");
        Check.Require((await Send(api,"host.unknown",new {},hello.Instance)).Status == "unsupported","Unknown operation accepted");
    }

    private static async Task FirstPair(Fixture fresh, HostApi api, HostInfo hello)
    {
        foreach (var args in new[] {new[] {"status"}, new[] {"pairs", "list"}})
            Check.Require((await fresh.Call(0, args)).Contains(Text.Get(TextKey.NoPairsYet)) && !File.Exists(fresh.PathToStore), "Fresh read created a store");
        await fresh.Call(0, "host", "start");
        var pair = await fresh.Add("First"); Check.Require(File.Exists(fresh.PathToStore) && pair.Roots != null && pair.Rules.FirstSyncs is [] or [{ Differs: FirstRunPolicy.LocalWins }], "First add did not create and bind the pair");
        var id = pair.Id;
        async Task<PairInfo> Facts() => (PairInfo)(await Send(api,"pair.get",new {id},hello.Instance)).Value!;
        var live = await Facts();
        Check.Require(live.ProblemText == null && live.CurrentLog is {} log && log == fresh.Host.CurrentLog(id)?.Id,"Pair status did not identify its active log");
        Check.Require((await Send(api,"pair.setPaused",new {id,paused=true},"old")).Status == "stale" &&
            (await Send(api,"pair.setPaused",new {id,paused=true,other=true},hello.Instance)).Status == "invalid" &&
            !fresh.Host.Store!.Pairs.Find(id)!.Rules.Paused,"Invalid or stale pause changed the pair");
        await fresh.Call(0,"pause");
        await fresh.Host.Store!.Pairs.SetPairErrorAsync(id,nameof(TextKey.FailLocalNoSpace),default);
        var paused = await Facts();
        Check.Require(paused.CurrentLog == null && paused.ProblemText?.Contains("not enough disk space") == true,"Paused pair did not report its readable problem");
        await fresh.Host.Store.Pairs.SetPairErrorAsync(id,null,default);
        Check.Require((await Send(api,"pair.update",new {id,dropboxIcon=true,ignores=Array.Empty<IgnoreRule>()},hello.Instance)).Status == "invalid" && !fresh.Host.Store!.Pairs.Find(id)!.Rules.DropboxIcon,"Mixed icon and ignore patch accepted");
        Check.Require((await Send(api,"pair.update",new {id,newFilesOnlineOnly=true},hello.Instance)).Status == "ok" && fresh.Host.Store!.Pairs.Find(id)!.Rules.NewFilesOnlineOnly,"Update did not commit");
        Check.Require((await Send(api,"pair.setExclusion",new {id,rows=new[]{new{path="Folder",state="both"}}},hello.Instance)).Status == "ok" && fresh.Host.Store!.Pairs.Find(id)!.Rules.Exclusions.Count == 1,"Typed exclusion missing");
        Check.Require((await Send(api,"item.list",new {pair=id,view="notices"},hello.Instance)).Value is Page<ItemInfo> { Items.Count:0, Next:null },"Empty notice page changed meaning");
        Check.Require((await Send(api,"item.deleteRefusedVersion",new {pair=id,path="missing",version="old"},hello.Instance)).Status == "stale","Missing refusal was accepted");
        Check.Require((await Send(api,"pair.repair",new {id},hello.Instance)).Status == "refused","Paused repair reported completion");
        Check.Require((await Send(api,"run.list",new {pair=id},hello.Instance)).Value is Page<RunInfo> { Items.Count:1 },"Pausing lost the first run history");
        Check.Require((await Send(api,"run.lines",new {pair=id,log=ResourceNames.NewId()},hello.Instance)).Status == "missing","Missing log was treated as readable");
        await RepairNeedsRunningPair(fresh, api, hello, pair);
        await fresh.Call(0, "pairs", "remove", "--pair", pair.Id, "--choice", "download");
        Check.Require(Directory.Exists(pair.LocalRoot) && (await fresh.Host.Store!.Pairs.ListAsync(default)).Count == 0, "Removal affected user files or retained the pair");
    }

    private static async Task RepairNeedsRunningPair(Fixture fresh, HostApi api, HostInfo hello, PairDef pair)
    {
        var id = pair.Id;
        await fresh.Call(2, "repair", "--pair", "unknown"); await fresh.Call(2, "repair", "--pair", pair.Id);
        await fresh.Call(0, "pause", "--pair", pair.Id);
        Check.Require((await fresh.Call(2, "repair", "--pair", pair.Id)).Contains(Text.Get(TextKey.PairNotSyncing, (TextArg.Pair, pair.Name))), "Paused pair repair did not name the pair");
        Check.Require(fresh.Host.CurrentLog(id) == null && fresh.Host.Store!.Pairs.RepairOwed(id) == null, "Repair launched a paused pair or saved work");
        await fresh.Call(0, "resume", "--pair", id);
        await fresh.Host.DetachAccount([pair],pair.ConnectionId);
        Check.Require(fresh.Host.CurrentLog(id) == null, "Fixture runner did not stop");
        bool requested = false;
        var repaired = await Send(api,"pair.repair",new {id},hello.Instance,e => {
            requested |= e is RunEvent { FullRepair: true, Detail: LogLine.Requested, Outcome: LogLine.InProgressOutcome };
            return Task.CompletedTask;
        });
        Check.Require(requested && repaired is { Status: ApiResult.Ok, Value: RunEvent { FullRepair: true, SuccessfulRepairEnd: true } } && fresh.Host.CurrentLog(id) != null,
            "Repair did not restart the stopped pair and return its completed full scan");
    }

    /// <summary>A policy hold starts no pair, and its release and return keep the user's own pauses.</summary>
    private static async Task HeldHost()
    {
        await using var held = new Fixture();
        await held.Host.SetRunnersHeldAsync(true,default); await held.Start();
        var commands=new Commands(held.Folder.FullName,held.Commands.Api,new(_ => null, (_,_) => { }, _ => { }));
        var account = Connections.CreateConnectionId("fixture-account");
        var root = commands.ProductRoot;
        commands.Connections.SetConnected(commands.ProductRoot,ref root,account,true);
        Check.Require((await new HostApi(held.Host,commands).Call("account.disconnect",new AccountId(account))).IsOk() &&
            !commands.Connections.Read(commands.ProductRoot).Contains(account), "Held host did not disconnect the account");
        var active=await held.Add("Active"); var paused=await held.AddPaused("Paused");
        Check.Require(held.Host.CurrentLog(active.Id)==null && !active.Rules.Paused, "Policy hold started or paused the new pair");
        await held.Host.SetRunnersHeldAsync(false,default);
        Check.Require(held.Host.CurrentLog(active.Id)!=null && held.Host.CurrentLog(paused.Id)==null, "Release did not preserve user pause");
        await held.Host.SetRunnersHeldAsync(true,default);
        Check.Require(held.Host.CurrentLog(active.Id)==null && !held.Host.Store!.Pairs.Find(active.Id)!.Rules.Paused, "Holding a running pair changed its pause setting");
    }

    private static async Task RefusedStore()
    {
        await using var refused = new Fixture();
        using (var source = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = refused.PathToStore, Pooling = false }.ToString())) {
            source.Open(); using var command = source.CreateCommand();
            command.CommandText = "PRAGMA user_version=99"; command.ExecuteNonQuery();
        }
        await refused.Start();
        var status = await refused.Call(0, "status");
        Check.Require(status.Contains(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, "99"))) && await refused.Call(1, "pairs", "list") == status, "Failed store open must serve only the refusal");
        await refused.Call(0, "host", "stop"); Check.Require(refused.Stopping, "Failed store open must allow stop");
    }

    public static async Task Run()
    {
        await Check.Within("global removal on resume", ct => HeldIgnore(false, true, false, ct, global: true));
        await GlobalIgnores();
        foreach (var id in LogFilesChecks.PairIds) await IndexedHistory(id);
        await Check.All(
            new("global addition, two running and one paused", () => RunningIgnores(false, false, false, default)),
            new("global removal, two running and one paused", () => RunningIgnores(true, false, false, default)),
            new("global removal under own rule keeps the first pending request", () => RunningIgnores(true, true, false, default)),
            new("failed global save", () => RunningIgnores(false, false, true, default)),
            new(nameof(GlobalDuringScan), GlobalDuringScan),
            new("paused rule edits", () => Check.Within("paused rule edits", ct => RuleEdits(false, ct))),
            new("running rule edits", () => Check.Within("running rule edits", ct => RuleEdits(true, ct))));
        await GoogleFoldersOnly();
        await Check.Within("Google account admission", GoogleAdmission);
        await RefusedCatalog();
        await BrokenUploadDelivery();
        await SingleFileFailures();
        TechnicalCauses();
        await Check.Within("an accepted Repair outlived a network hold", RepairAcceptance);
        await Check.Within("a running Repair was cancelled", CancelRepair);
        foreach (var (network, paused, networkFirst) in new[] { (true, false, false), (false, true, false), (true, true, false), (true, true, true) })
            await Check.Within($"an ignore edit during a hold took effect (network: {network}, paused: {paused}, network first: {networkFirst})",
                ct => HeldIgnore(network, paused, networkFirst, ct));
        await EndedMemberRules();
        await DriveTypes();
        await FailingBin();
        await FreshHost();
        await HeldHost();
        await RefusedStore();
        await HostContractChecks.AccountChange(); await HostContractChecks.PcFolderWithoutPair(); await HostContractChecks.AddKeepsIgnores(); await HostContractChecks.AddDefaultIgnores(); await HostContractChecks.PairPreviewsWakeNobody(); await HostContractChecks.RootsConfirmedTooLate(); await HostContractChecks.DropboxFolderKeepsItsName(); await HostContractChecks.DisplaySafeRefusals();
    }
}
