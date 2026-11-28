using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Massdex.SyncShark.Engine.Executor;
using Massdex.SyncShark.Engine.Planner;

namespace Massdex.SyncShark.Engine.Run;

/// <summary>Owns the store, pair membership and the lifetime of the pair runners.</summary>
public sealed class Host(Func<bool,CancellationToken,Task<IStore?>> openStore,
    Func<PairConfig,IStore,Func<PathScope>,Action<RunEvent>,(ISide Local,ISide Dropbox)> sides,
    EngineSettings settings, ILogFiles logs, TimeProvider clock, Func<CancellationToken,Task<string>> connect,
    Func<string,CancellationToken,Task> disconnect)
{
    private readonly Func<PairConfig,IStore,Func<PathScope>,Action<RunEvent>,CancellationToken,Task<(ISide Local,ISide Dropbox)>> openSides =
        (pair,db,scope,events,_) => Task.FromResult(sides(pair,db,scope,events));

    private readonly Func<string,DriveType,CancellationToken,Task>? trim;
    private Dictionary<string,VolumeTrim>? startupVolumes;
    private readonly Action<PairConfig>? reserve;
    private readonly Func<PairConfig,CancellationToken,Task>? releaseReservation;
    private readonly CancellationTokenSource shutdown=new();

    /// <summary>Compose cancellable per-pair adapters, including initial namespace resolution, inside the pair failure boundary.</summary>
    public Host(Func<bool,CancellationToken,Task<IStore?>> openStore,
        Func<PairConfig,IStore,Func<PathScope>,Action<RunEvent>,CancellationToken,Task<(ISide Local,ISide Dropbox)>> sides,
        EngineSettings settings,ILogFiles logs,TimeProvider clock,Func<CancellationToken,Task<string>> connect,Func<string,CancellationToken,Task> disconnect, Func<string,DriveType,CancellationToken,Task>? trim=null, Action<PairConfig>? reserve=null,Func<PairConfig,CancellationToken,Task>? releaseReservation=null,
        Func<bool,CancellationToken,Task<IStore?>>? openReader=null)
        : this(openStore,(_,_,_,_) => throw new InvalidOperationException(),settings,logs,clock,connect,disconnect) { openSides=sides; this.trim=trim; this.reserve=reserve; this.releaseReservation=releaseReservation; this.openReader=openReader; }
    // Opens a query's own read-only connection to the published image (true: one snapshot for every read), so a held command never queues status, pairs or notices.
    // shortcut: a host composed without one (test doubles) still reads its writer under commands; production always passes it.
    private readonly Func<bool,CancellationToken,Task<IStore?>>? openReader;

    private readonly SemaphoreSlim commands = new(1, 1);
    private readonly ConcurrentDictionary<string,HostMember> members = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string,byte> paused = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stopped = new();
    // The provider work of the command now holding `commands`, and the preempting commands waiting for it; each cancels the first.
    private CancellationTokenSource? gatedWork; private int preempting;
    private volatile bool allPaused, refused;
    private string? startupMessage;
    private IStore? store;
    private IReadOnlyList<PairConfig>? publishedPairs;
    private HostLifecycle? life;
    private HostPairs? pairs;

    // Member lifetime and pair configuration act on this state; both views are stateless, so a racing second instance is equivalent.
    internal HostLifecycle Life => life ??= new(this);
    private HostPairs Pairs => pairs ??= new(this);
    internal IStore? Store => store;
    internal EngineSettings Settings => settings;
    internal ILogFiles Logs => logs;
    internal TimeProvider Clock => clock;
    internal SemaphoreSlim Commands => commands;
    internal ConcurrentDictionary<string,HostMember> Members => members;
    internal ConcurrentDictionary<string,byte> Paused => paused;
    internal CancellationTokenSource Stopped => stopped;
    internal CancellationTokenSource Shutdown => shutdown;
    internal IReadOnlyList<PairConfig>? PublishedPairs { get => publishedPairs; set => publishedPairs=value; }
    internal Func<string,DriveType,CancellationToken,Task>? Trim => trim;
    internal Func<PairConfig,CancellationToken,Task>? ReleaseReservation => releaseReservation;
    internal Func<PairConfig,IStore,Func<PathScope>,Action<RunEvent>,CancellationToken,Task<(ISide Local,ISide Dropbox)>> OpenSides => openSides;

    /// <summary>Signals the pipe owner only after callbacks have drained.</summary>
    public CancellationToken Stopping => stopped.Token;
    /// <summary>A refused switch serves status only; a warning after publication still permits startup.</summary>
    public void SetStartupMessage(string message, bool refused) { startupMessage = message; this.refused = refused; }

    /// <summary>Reserve startup members before independent bindings. Trim a volume after its last member attempts finite replay, not after settlement.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await commands.WaitAsync(ct);
        try
        {
            logs.Prune(HostLifecycle.LogFolder,TimeSpan.FromDays(settings.LogRetentionDays),clock.GetUtcNow());
            if (await Open(false,ct)==null) return;
            var pairs=await Configurations(ct);
            // Attach surviving configured KEEP rules to their bound rows before a restart's renames can lose the old keys (K06).
            for(var i=0;i<pairs.Count;i++)
                if(pairs[i].Exclusions.Any(e=>e.Keep && e.KeptBy is null)) pairs[i]=await store!.EnrollKeepsAsync(pairs[i],ct);
            lock(members) publishedPairs=pairs;
            foreach(var p in pairs) { reserve?.Invoke(p); if(!members.ContainsKey(p.PairId)) Life.Attach(p); }
            if(startupVolumes==null)
            {
                startupVolumes=VolumeTrim.Register(pairs);
                foreach(var (id,group) in startupVolumes) members[id].Trim=group;
            }
            foreach(var p in pairs)
            {
                var m=members.TryGetValue(p.PairId,out var existing) ? existing : Life.Attach(p);
                if((m.Stop==null || m.Live.IsCompleted) && m.Setup.IsCompleted && !IsPaused(p.PairId)) Life.Launch(m,pairs);
            }
        }
        finally { commands.Release(); }
    }
    /// <summary>Stop admitting work and keep the pipe reachable until every runner drains.</summary>
    public Task StopAsync(CancellationToken ct)
    {
        shutdown.Cancel(); // before the gate, so gated provider work (GatedWork) ends and releases it
        return Command(async () =>
        {
        try { await Task.WhenAll(members.Values.Select(HostLifecycle.Drain)); }
        finally
        {
            try { if(startupVolumes!=null) await Task.WhenAll(startupVolumes.Values.Distinct().Select(v=>v.Work)); }
            finally { members.Clear(); store?.Dispose(); store=null; stopped.Cancel(); }
        }
        },ct);
    }
    /// <summary>Pause the selected pair or all pairs in this session.</summary>
    public async Task PauseAsync(string? pairId,CancellationToken ct)
    {
        await Preempt(ct);
        try
        {
        if (pairId == null) allPaused=true; else paused[pairId]=0;
        await Task.WhenAll(Selected(pairId).Select(async m => { await HostLifecycle.Drain(m); await Life.Membership(m,false,ct); }));
        }
        finally { commands.Release(); }
    }
    /// <summary>Resume from settled source positions unless the other pause still applies.</summary>
    public Task ResumeAsync(string? pairId,CancellationToken ct) => Command(async () =>
    {
        if (pairId == null) allPaused=false; else paused.TryRemove(pairId,out _);
        var pairs=await Configurations(ct);
        // Only a stored pair resumes: a pair being added is a member before its row commits, and its add starts it.
        // An ended AutoSync's Stop is retired, not disposed: it links only to the Opening that Launch cancels and disposes.
        foreach(var p in pairs) if((pairId==null || p.PairId==pairId) && members.TryGetValue(p.PairId,out var m) && !IsPaused(p.PairId) && m.Setup.IsCompleted)
        { lock(m) if(m.Live.IsCompleted && Volatile.Read(ref m.Closing)==0) m.Stop=null; if(m.Stop==null) Life.Launch(m,pairs); }
    },ct);
    private IEnumerable<HostMember> Selected(string? id) => id == null ? members.Values : members.TryGetValue(id,out var m) ? [m] : [];
    /// <summary>Global pause outranks a per-pair resume.</summary>
    public bool IsPaused(string pairId) => allPaused || paused.ContainsKey(pairId);
    // Ends the gated provider work now holding the gate before waiting; Hold ends one that takes the gate while this waits.
    private async Task Preempt(CancellationToken ct)
    {
        Interlocked.Increment(ref preempting);
        try { try { Volatile.Read(ref gatedWork)?.Cancel(); } catch(ObjectDisposedException) { } await commands.WaitAsync(ct); }
        finally { Interlocked.Decrement(ref preempting); }
    }
    internal async Task Command(Func<Task> body,CancellationToken ct,bool preempt=false)
    { await (preempt ? Preempt(ct) : commands.WaitAsync(ct)); try { await body(); } finally { commands.Release(); } }
    // Gated provider work ends with the host, its member's lifetime, or a preempting command; ordinary commands still queue behind it.
    internal async Task<T> GatedWork<T>(HostMember m,CancellationToken ct,Func<CancellationToken,Task<T>> work)
    {
        CancellationTokenSource source; lock(m) source=CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token,m.Opening?.Token ?? CancellationToken.None);
        using(source)
        {
            Hold(source);
            try { source.Token.ThrowIfCancellationRequested(); return await work(source.Token); } // a Pause already waiting or a Stop ends it before any provider work
            finally { Interlocked.CompareExchange(ref gatedWork,null,source); }
        }
    }
    private void Hold(CancellationTokenSource source) { Interlocked.Exchange(ref gatedWork,source); if(Volatile.Read(ref preempting)!=0) source.Cancel(); }
    // Root readiness can wait on the provider: as gated work, Pause and Stop end it.
    internal Task<HostMember> Ready(PairConfig p,CancellationToken ct) => GatedWork(members.TryGetValue(p.PairId,out var m) ? m : Life.Attach(p),ct,work=>Life.Ready(p,work));
    internal async Task<IStore?> Open(bool firstAdd,CancellationToken ct)
    {
        if (refused || stopped.IsCancellationRequested) return null;
        if (store is null && await openStore(firstAdd,ct) is {} opened) { store=opened; opened.PairChanged=OnPairChanged; opened.ScopesOwed=id=>{ if(members.TryGetValue(id,out var m)) Life.WakeRepair(m); }; }
        return store;
    }
    // Republish the committed pair so per-row scope (ScopeNow) sees a keep edit or root settlement before the caller returns.
    private void OnPairChanged(PairConfig pair)
    {
        lock(members)
        {
            if (!members.TryGetValue(pair.PairId,out var m)) return;
            m.Pair=pair;
            // Before Start publishes the pair set, keep the set this member's scope was observed with.
            if (m.Paths!=null) m.Paths=new(pair,publishedPairs ?? m.Paths.AllPairs,m.Type,settings.DefaultIgnoreRules);
        }
    }
    internal async Task<List<PairConfig>> Configurations(CancellationToken ct,bool diagnose=true)
    {
        var pairs=new List<PairConfig>(); if (store != null) await foreach (var p in diagnose ? store.DiagnosedPairsAsync(ct) : store.PairsAsync(ct)) pairs.Add(p); return pairs;
    }
    internal static EngineRequestException Unknown(string id) => new(TextKey.PairUnknown,(TextArg.Pair,id));
    internal async Task<PairConfig> Required(string id,CancellationToken ct) => (!members.TryGetValue(id,out var member) || Volatile.Read(ref member.Closing)==0) && await Open(false,ct) is { } db && await db.PairAsync(id,ct) is { } p ? p : throw Unknown(id);
    /// <summary>List stored configurations without creating storage.</summary>
    public async IAsyncEnumerable<PairConfig> PairsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        if (openReader!=null)
        {
            using var reader=await Reader(false,ct);
            if (reader!=null) await foreach (var p in reader.PairsAsync(ct)) yield return p;
            yield break;
        }
        await commands.WaitAsync(ct);
        try { if (await Open(false,ct) is { } db) await foreach (var p in db.PairsAsync(ct)) yield return p; }
        finally { commands.Release(); }
    }
    // A refused or stopped host serves no stored data; an absent image is no data, never created.
    private async Task<IStore?> Reader(bool snapshot,CancellationToken ct) => refused || stopped.IsCancellationRequested ? null : await openReader!(snapshot,ct);
    /// <summary>Only explicit first add can create storage. Bind both actual roots before publishing.</summary>
    public Task AddPairAsync(PairConfig pair,CancellationToken ct) => Pairs.AddPairAsync(pair,ct);
    // Callers own commands on entry and exit. Never hold it across an item's queue dependency.
    internal async Task OutsideCommands(Func<Task> work)
    {
        var held=Interlocked.Exchange(ref gatedWork,null); commands.Release();
        try {await work();} finally {await Preempt(CancellationToken.None); if(held!=null) Hold(held);}
    }
    /// <summary>Remove atomically with the returned owner scopes; keep a refused pair intact.</summary>
    public Task<TextKey?> RemovePairAsync(string pairId,CancellationToken ct) => Pairs.RemovePairAsync(pairId,ct);
    /// <summary>Re-admit only when both observed roots still match the saved identities.</summary>
    public async Task BindAsync(string pairId,CancellationToken ct)
    {
        HostMember m; Task drain;
        await Preempt(ct);
        try {var p=await Required(pairId,ct);m=members.TryGetValue(pairId,out var existing)?existing:Life.Attach(p);drain=HostLifecycle.Drain(m);}
        finally {commands.Release();}
        await drain;
        Task setup;
        await Preempt(ct);
        try
        {
            if(stopped.IsCancellationRequested || Volatile.Read(ref m.Closing)!=0 || !members.TryGetValue(pairId,out var current) || current!=m) throw Unknown(pairId);
            if(m.Setup.IsCompleted && m.Stop==null) Life.Launch(m,await Configurations(ct));
            setup=m.Setup;
        }
        finally {commands.Release();}
        await setup.WaitAsync(ct);
        if(!m.Admitted) throw new EngineRequestException(TextKey.PairAwaitingDecision,(TextArg.Pair,pairId));
    }
    /// <summary>Validate the path before provider access; preview and apply use the executor's eligibility.</summary>
    public Task<(ExclusionOutcome? Outcome,long CopyFiles,long CopyBytes,long RemoveFiles,long RemoveBytes,string? RecoveryPlace,TextKey? Cause)> SetExclusionAsync(string pairId,Exclusion exclusion,bool include,bool confirmed,CancellationToken ct) =>
        Pairs.SetExclusionAsync(pairId,exclusion,include,confirmed,ct);
    /// <summary>Retain bindings and request a comparison if an ignore rule was lifted.</summary>
    public Task SetIgnoresAsync(string pairId,IReadOnlyList<string> rules,CancellationToken ct) => Pairs.SetIgnoresAsync(pairId,rules,ct);
    /// <summary>Run explicit Repair on the pair's shared queue; its run log is also shown live on the waiting command's output, per-file effects only when asked.</summary>
    public async Task RepairAsync(string pairId,CancellationToken ct,TextWriter? live=null,bool showFiles=false)
    {
        Task run; LiveOutput? view=null;
        await commands.WaitAsync(ct);
        try
        {
            var p=await Required(pairId,ct);
            if(!p.Enabled || IsPaused(pairId)) throw new EngineRequestException(TextKey.PairDisabled,(TextArg.Pair,pairId));
            var m=await Life.Ready(p,ct);
            CancellationToken life; lock(m) life=m.Stop?.Token ?? default; // the lifetime this command's failure may re-arm; default owns nothing
            run=Life.ClaimRepair(m,ct,async token=>{
                await store!.OweRepairAsync(pairId,Side.Dropbox,"requested",token);
                try { await Life.ManualRepair(m,token,live,showFiles,shown=>view=shown); }
                catch(Exception error) when(!token.IsCancellationRequested && !ChangedUnderneathException.RootLost(m.Pair,error)) { if(await Life.OwedFailed(m,token)) Life.Rewake(m,error,life); try { await Life.HandOff(m,null,token); } catch(Exception missed) { Life.Rewake(m,missed,life); } throw; } // owed work re-woken; a scope owed during the run is woken, or given the one retry when that wake read fails; the original error is rethrown and logged once by ClaimRepair
                // The explicit path runs no scope pass; a scope an item commit owed during the full run still needs its own run.
                try { await Life.HandOff(m,null,token); } catch(OperationCanceledException) when(token.IsCancellationRequested) { } catch(Exception missed) { Life.Rewake(m,missed,life); throw; } // a failed wake read keeps the one retry; a Stop during the wake read keeps the finished result, owed scopes stay saved for the next start
            },true)!;
        }
        finally { commands.Release(); }
        try { await run; }
        finally { view?.Dispose(); } // the command, not the member task, waits for its output
    }
    /// <summary>Read stored status and any startup switch refusal or warning.</summary>
    public async Task<string> StatusAsync(string? pairId,CancellationToken ct)
    {
        var shown=new HashSet<string>(StringComparer.Ordinal); // the pairs the stored result projects; live counters follow only these
        if (openReader!=null)
        {
            if (refused) return startupMessage ?? Text.Get(TextKey.StatusUnavailable);
            using var reader=await Reader(true,ct);
            return Pending(reader!=null ? await new Status().ReadAsync(reader,pairId,ct,null,shown) : Text.Get(TextKey.NoPairsYet));
        }
        await commands.WaitAsync(ct);
        try
        {
            if (refused) return startupMessage ?? Text.Get(TextKey.StatusUnavailable);
            return Pending(await Open(false,ct) is { } db ? await new Status().ReadAsync(db,pairId,ct,null,shown) : Text.Get(TextKey.NoPairsYet));
        }
        finally { commands.Release(); }
        string Pending(string result)
        {
            // Changes admitted but not yet settled: Dropbox changes wait to reach this PC, PC changes wait to reach Dropbox.
            foreach(var m in Selected(pairId).Where(m=>shown.Contains(m.Pair.PairId)).OrderBy(m=>m.Pair.PairId,StringComparer.Ordinal))
                result+=Environment.NewLine+Text.Get(TextKey.StatusPendingIncoming,(TextArg.Pair,m.Pair.PairId),
                    (TextArg.Count,m.Queue.Pending(Side.Dropbox).ToString(CultureInfo.InvariantCulture)),(TextArg.Total,m.Queue.Pending(Side.Local).ToString(CultureInfo.InvariantCulture)));
            return startupMessage==null ? result : startupMessage+Environment.NewLine+result;
        }
    }
    /// <summary>Expose the exact reviewed notice, never just a reusable numeric ID.</summary>
    public async IAsyncEnumerable<Notice> NoticesAsync(string pairId,[EnumeratorCancellation] CancellationToken ct)
    {
        IStore? db;
        if (openReader!=null)
        {
            using var reader=await Reader(false,ct);
            if (reader!=null) await foreach (var n in reader.NoticesAsync(pairId,ct)) yield return Project(n);
            yield break;
        }
        await commands.WaitAsync(ct);
        try { db=await Open(false,ct); } finally { commands.Release(); }
        // The stream has its own connection; never hold commands while a pipe client reads.
        if (db!=null) await foreach (var n in db.NoticesAsync(pairId,ct)) yield return Project(n);
    }
    private static Notice Project(Notice n) => n with {Choices=Resolutions.Choices(n),Reviewed=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(n with {Reviewed=null,At=n.Kind==NoticeKind.Failure?default:n.At})))};
    /// <summary>Apply only an allowed choice to the same version the caller reviewed.</summary>
    public Task ResolveAsync(string pairId,long id,string reviewed,ResolutionChoice choice,string? name,CancellationToken ct)
    {
        var drive=choice is ResolutionChoice.FirstSync or ResolutionChoice.SyncNormally; // drive resolution drains its member (Resolutions.cs:16)
        return Command(async () =>
        {
            var p=await Required(pairId,ct); var n=await store!.NoticeAsync(pairId,id,ct);
            if (n==null || Project(n).Reviewed!=reviewed) throw new EngineRequestException(TextKey.ResolveStale,(TextArg.Id,id.ToString()));
            if (!Resolutions.Choices(n).Contains(choice)) throw new EngineRequestException(TextKey.ResolveBadChoice,(TextArg.Id,id.ToString()),(TextArg.Choice,choice.ToString()));
            if (choice is ResolutionChoice.Ignore or ResolutionChoice.Unignore)
            {
                if(!await store.UpdateNoticeVisibilityAsync(pairId,n,choice==ResolutionChoice.Ignore,ct)) throw new EngineRequestException(TextKey.ResolveStale,(TextArg.Id,id.ToString()));
                return;
            }
            if (n.Kind==NoticeKind.DriveChange && drive) { await ResolveDriveChangeAsync(pairId,p,n,choice,ct); return; }
            var m=await Ready(p,ct);
            if(choice==ResolutionChoice.Retry)
            {
                try { await GatedWork(m,ct,async work=>{ await RetryNoticeAsync(p,m,n,work); return true; }); }
                catch(Exception error) when(PartialSettlement(error) && !shutdown.IsCancellationRequested) { await Life.HandOff(m,null,ct); throw; } // a settled job may have owed a scope before an independent failure; a stopping host has no store to hand off to
                await Life.HandOff(m,null,ct); return;
            }
            if (choice==ResolutionChoice.BindRoots) { await Life.Membership(m,false,ct); Life.Start(m); return; }
            var outcome=await GatedWork(m,ct,work=>new Resolve().ApplyAsync(p,settings,m.Event,m.Paths,n,choice,name,m.Local,m.Dropbox,store!,
                (s,side,f,token)=>Populate(m,s,side,f,token),(b,before,after,token)=>Compare(m,b,before,after,token),work,m.Queue.Held));
            await Life.HandOff(m,null,ct); // a page-independent hop can owe a scope before the enclosing settle returns
            if(outcome!=EffectOutcome.Applied) throw new EngineRequestException(n.Cause,(TextArg.Path,n.Path));
        },ct,preempt:drive);
    }
    // Accept the drive the pair now reads only when the Dropbox root is unchanged, then re-admit the member on it.
    private async Task ResolveDriveChangeAsync(string pairId,PairConfig p,Notice n,ResolutionChoice choice,CancellationToken ct)
    {
        var member=members.TryGetValue(pairId,out var existing) ? existing : Life.Attach(p);
        await HostLifecycle.Drain(member); var (roots,drive,_)=await Life.ReadRoots(member,ct,true);
        if (roots?.IsValid()!=true || drive==null || p.Roots==null || roots.Dropbox!=p.Roots.Dropbox) throw new EngineRequestException(TextKey.RootUnavailable);
        var updated=p with {Roots=roots,Drive=drive};
        if (!await store!.ResolveDriveAsync(updated,n,choice,ct)) throw new EngineRequestException(TextKey.ResolveStale,(TextArg.Id,n.Id.ToString()));
        // Use the committed reset view (PairChanged already reloaded it); the pre-reset snapshot still describes the old bindings (K04).
        member.Pair=await store!.PairAsync(pairId,ct) ?? await Required(pairId,ct);
        await Life.Membership(member,true,ct); member.Local=null!; member.Dropbox=null!; await Life.Observe(member,await Configurations(ct),ct,null); await Life.Membership(member,false,ct); Life.Start(member);
    }
    // Retry the reviewed notice's held inputs and pending job, then its own retry; a put-back also re-attempts its footprint's owners.
    private async Task RetryNoticeAsync(PairConfig p,HostMember m,Notice n,CancellationToken ct)
    {
        var pairId=p.PairId; var id=n.Id;
        var held=m.Queue.RetryHeldAsync(null,ct,n);
        var jobs=m.Runner.Unfinished.CheckAsync(p,settings,m.Event,m.Paths,null,m.Local,m.Dropbox,store!,m.Queue.Held,
            (s,side,f,token)=>Populate(m,s,side,f,token),(b,before,after,token)=>Compare(m,b,before,after,token),ct,reviewed:n,refused:AutoSync.JobRefused(settings,m.Event));
        try { await jobs; }
        catch { try { if(!held.IsCompleted) await OutsideCommands(()=>held); await held; } catch { } throw; } // observe the held attempt's settlement; the job failure stays the result
        if(!held.IsCompleted) await OutsideCommands(()=>held); // A queued publication needs commands to commit.
        var found=await held;
        if(!members.TryGetValue(pairId,out var current) || current!=m || Volatile.Read(ref m.Closing)!=0) throw Unknown(pairId);
        if(await store!.NoticeAsync(pairId,id,ct) is not {} saved) return;
        if(!saved.Matches(n)) throw new EngineRequestException(TextKey.ResolveStale,(TextArg.Id,id.ToString()));
        if(found && n.Kind!=NoticeKind.PutBack) { await Life.HandOff(m,null,ct); throw new EngineRequestException(TextKey.WaitItemRetry,(TextArg.Id,id.ToString())); } // still open: its attempt waits or is parked
        await new Retries(m.Runner.Unfinished).RetryAsync(m.Pair,settings,m.Event,m.Paths,n,m.Local,m.Dropbox,store,m.Queue.Held,
            (s,side,f,token)=>Populate(m,s,side,f,token),(b,before,after,token)=>Compare(m,b,before,after,token),ct,m.Queue.CoversHop);
        if(n.Kind==NoticeKind.PutBack && await store.NoticeAsync(pairId,id,ct) is {} remaining)
            throw new EngineRequestException(remaining.Matches(n)?TextKey.WaitItemRetry:TextKey.ResolveStale,(TextArg.Id,id.ToString()));
        // A closed put-back ends its ancestor removal's custody; re-attempt only held inputs overlapping this notice's footprint.
        if(n.Kind==NoticeKind.PutBack)
        {
            var owners=m.Queue.RetryHeldAsync(await Pairs.Mapped(m.Pair,n.Subject.EndpointSide(n.Path)??Side.Local,n.Path,ct),ct);
            if(!owners.IsCompleted) await OutsideCommands(()=>owners);
            await owners;
        }
    }
    internal Task Populate(HostMember m,Scope s,Side side,Recovery.Folder f,CancellationToken ct) => AutoSync.PopulateAsync(m.Pair,settings,m.Event,m.Paths,s,side,f,m.Local,m.Dropbox,store!,ct);
    internal Task Compare(HostMember m,SyncedEntry? b,Scope before,Scope? after,CancellationToken ct) => Repair.RunAsync(m.Pair,settings,m.Event,m.Paths,m.Queue,m.Local,m.Dropbox,store!,null,(b,before,after),ct);
    /// <summary>Match a newly saved token to already-held news on the same pair.</summary>
    public async Task InstalledAsync(AcceptedJob job,CancellationToken ct)
    {
        if (!members.TryGetValue(job.PairId,out var m)) throw Unknown(job.PairId);
        try { await m.Runner.Unfinished.InstalledAsync(job,m.Queue.Held,c=>m.Runner.Unfinished.CheckAsync(m.Pair,settings,m.Event,m.Paths,c,m.Local,m.Dropbox,store!,m.Queue.Held,
            (s,side,f,token)=>Populate(m,s,side,f,token),(b,before,after,token)=>Compare(m,b,before,after,token),ct,refused:AutoSync.JobRefused(settings,m.Event))); }
        catch(Exception error) when(PartialSettlement(error)) { if(!ct.IsCancellationRequested) await Life.Failed(m,error,ct); await Life.HandOff(m,null,ct); throw; } // the terminal move may have owed a scope before an independent failure
        catch(Exception error) when(!ct.IsCancellationRequested) { await Life.Failed(m,error,ct); throw; } // an ordinary install-check fault gets the pair's one deduplicated Failure notice; the saved job is checked at its next opportunity
        await Life.HandOff(m,null,ct); // a page-independent terminal move can owe a scope before its job settles
    }
    private static bool PartialSettlement(Exception error) => error is ItemFailedException or InventoryIncompleteException;
    /// <summary>Connect through the configured credential owner.</summary>
    public Task<string> ConnectAsync(CancellationToken ct) => connect(ct);
    /// <summary>Pause affected pairs before disconnecting; leave files and bindings intact.</summary>
    public Task DisconnectAsync(string connectionId,CancellationToken ct) => Command(async () =>
    { var affected=members.Values.Where(m=>m.Pair.ConnectionId==connectionId).ToArray(); foreach(var m in affected) paused[m.Pair.PairId]=0; await Task.WhenAll(affected.Select(async m=>{ await HostLifecycle.Drain(m); await Life.Membership(m,false,ct); m.Local=null!; m.Dropbox=null!; m.Admitted=false; })); await disconnect(connectionId,ct); },ct,preempt:true);
}
