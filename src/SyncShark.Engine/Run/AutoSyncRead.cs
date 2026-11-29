namespace Massdex.SyncShark.Engine.Run;

/// <summary>One AutoSync read: both sources' intake, their settling pages and the evidence interval they share.</summary>
internal sealed class AutoSyncRead
{
    private readonly PairConfig pair; private readonly EngineSettings settings; private readonly Action<RunEvent> events; private readonly PathScope paths;
    private readonly WorkQueue queue; private readonly ISide local, dropbox; private readonly IStore store;
    private readonly (JournalPosition? Local,string? Dropbox)? captured; private readonly Action? attempted; private readonly CancellationToken ct;
    private readonly Func<(CancellationToken Wake,Func<CancellationToken,Task<JournalPosition?>> Rewind)>? journalReplay;
    private readonly CancellationTokenSource stop;
    private readonly Func<Func<(JournalPosition? Local,string? Dropbox),bool>?> proofNow;
    private readonly bool continueLive;
    private readonly Action<Exception>? aborted; // the boot owner's decision, offered each real fault before it is recorded
    private readonly HashSet<Task> pending=new();
    private AutoSync.ReadEvidence evidence;
    private int liveReset, liveSources;
    private Exception? failure;

    internal AutoSyncRead(PairConfig pair, EngineSettings settings, Action<RunEvent> events, PathScope paths, WorkQueue queue, ISide local, ISide dropbox, IStore store, (JournalPosition? Local,string? Dropbox)? captured, Action? attempted, CancellationToken ct,bool continueLive, Func<(CancellationToken Wake,Func<CancellationToken,Task<JournalPosition?>> Rewind)>? journalReplay, Action<Exception>? aborted=null)
    {
        (this.pair,this.settings,this.events,this.paths,this.queue,this.local,this.dropbox,this.store)=(pair,settings,events,paths,queue,local,dropbox,store);
        (this.captured,this.attempted,this.ct,this.continueLive,this.journalReplay,this.aborted)=(captured,attempted,ct,continueLive,journalReplay,aborted);
        stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        evidence=new(stop.Token);
        proofNow=()=>Volatile.Read(ref evidence).ForRemoval();
    }

    internal async Task RunAsync()
    {
        using(stop)
        {
            queue.ClaimProof(proofNow,live:captured==null || continueLive); // a continuous reader: AutoSync.RunAsync (captured null) or catch-up continuing live
            try {await AutoSync.FinishIntakeAsync(Intake(),()=>{if(!continueLive) attempted?.Invoke();},DrainAsync);}
            finally {evidence.Close(); queue.ReleaseProof(proofNow);}
        }
    }

    private void RestartEvidence(Side lost) {lock(pending) Volatile.Write(ref evidence,evidence.Restart(lost));}
    private async Task Intake()
    {
        try { await Task.WhenAll(new Source(this,local).ReadAsync(),new Source(this,dropbox).ReadAsync()); }
        catch(OperationCanceledException) when(Volatile.Read(ref liveReset)!=0 && !ct.IsCancellationRequested) { }
    }
    private void Abort(Exception error)
    {
        // Offer the fault to the boot decision, then save it, both before cancellation wakes the siblings: no recorded fault follows a boot.
        aborted?.Invoke(WorkQueue.Cause(error)); lock(pending) failure??=WorkQueue.Cause(error);
        stop.Cancel();
    }
    private async Task RetireAsync(Task work)
    {
        try {await work;}
        catch { /* Settle recorded the failure before cancelling intake. */ }
        finally {lock(pending) pending.Remove(work);}
    }
    private async Task DrainAsync()
    {
        Task[] remaining; lock(pending) remaining=pending.ToArray();
        try {await Task.WhenAll(remaining);}
        finally {lock(pending) if(failure!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();}
    }

    /// <summary>One source's reader: its position, cursor and finite target.</summary>
    private sealed class Source
    {
        private readonly AutoSyncRead read; private readonly ISide side; private readonly CancellationToken token;
        private string? cursor;
        private JournalPosition? position;
        private (JournalPosition? Local,string? Dropbox)? through;
        private bool live, resume, noticed=true; // noticed: this source's outage notice may be open, also from an earlier run
        internal Source(AutoSyncRead read,ISide side){this.read=read;this.side=side;token=read.stop.Token;live=read.captured==null;}

        internal async Task ReadAsync()
        {
            try
            {
                cursor = side.Side == Side.Dropbox ? await read.store.CursorAsync(read.pair.PairId,token) : null;
                position = side.Side == Side.Local && read.pair.Roots?.LocalVolumeKey() is {} volume ? await read.store.PositionAsync(volume,token) : null;
                through=read.captured;
                if (through is {} target && (side.Side==Side.Dropbox ? target.Dropbox==null : target.Local==null) && !BeginLive()) return;
                // Suspending reads stay in this loop so a page costs no extra Task layer.
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var replay=side.Side==Side.Local && through==null ? read.journalReplay?.Invoke() : null;
                    using var acquisition=replay is { Wake.CanBeCanceled:true } armed ? CancellationTokenSource.CreateLinkedTokenSource(token,armed.Wake) : null;
                    ChangePage page;
                    try
                    {
                        var readToken=acquisition?.Token ?? token;
                        readToken.ThrowIfCancellationRequested();
                        page=await AutoSync.ReadPageAsync(async t=>
                        {
                            if(resume) {through=(await side.BoundaryAsync(t)).Position is {} end ? (end,null) : null; resume=false;} // the journal's one finite resume from its committed position
                            return await (through is {} target ? side.ReadChangesAsync(cursor,position,(target.Dropbox,target.Local),t) : side.ReadChangesAsync(cursor,position,t));
                        },side.Side,read.settings,read.events,readToken,Alone);
                        if(noticed) await Notice(null,token);
                    }
                    catch(OperationCanceledException) when(!token.IsCancellationRequested && replay is {} wake && wake.Wake.IsCancellationRequested)
                    {
                        // Only acquisition yields; prior effects and the Dropbox feed retain their own lifetimes.
                        read.RestartEvidence(Side.Local);
                        position=await wake.Rewind(token) ?? position;
                        continue;
                    }
                    foreach(var uncertain in page.Uncertain) read.events(uncertain);
                    if (page.ContinuityLost) { if(await ResetAsync(page)) continue; break; }
                    if (!Register(page)) break;
                    if (through!=null && page.CaughtUp && !BeginLive()) break;
                }
            }
            catch(OperationCanceledException) when(Volatile.Read(ref read.liveReset)!=0 && !read.ct.IsCancellationRequested) {throw;}
            catch(Exception error) {read.Abort(error);throw;}
        }

        // A lasting fault backs off this source alone. A Local retry first re-authenticates its root (a lost root stays the host's root check), then resumes once to a fresh finite target.
        private async Task Alone(Exception error,CancellationToken t)
        {
            if(side.Side==Side.Local && (await side.RootAsync(t)).Local!=read.pair.Roots?.Local) throw new ChangedUnderneathException(read.pair.LocalRoot);
            resume=side.Side==Side.Local && live;
            await Notice(error,t);
        }
        // The source's outage is one pathless Info notice (its retry is automatic, so it offers no Retry), closed by the source's next page. A store fault is logged, never fatal to intake.
        private async Task Notice(Exception? error,CancellationToken t)
        {
            var cause=side.Side==Side.Local ? TextKey.JournalRepairRequired : TextKey.DropboxRefused;
            try
            {
                if(error!=null) await read.store.SaveNoticeAsync(read.pair.PairId,new(0,NoticeKind.Info,cause,string.Empty,new([],null),read.settings.Clock.GetUtcNow(),false),t);
                else await foreach(var n in read.store.NoticesAtAsync(read.pair.PairId,string.Empty,t)) if(n.Kind==NoticeKind.Info && n.Cause==cause) await read.store.CloseNoticeAsync(read.pair.PairId,n,t);
                noticed=error!=null;
            }
            catch(Exception fault) when(!t.IsCancellationRequested) { read.events(new(RunEventKind.Failed,nameof(IStore.SaveNoticeAsync),string.Empty,fault.Message,string.Empty){Error=fault}); }
        }

        /// <summary>False when a drained live reset already stopped intake.</summary>
        private bool Register(ChangePage page)
        {
            if (page.Changes.Count!=0 || page.Cursor!=cursor || page.Position!=position || Volatile.Read(ref read.evidence).NeedsRegistration(side.Side,page))
            {
                Task work;
                lock(read.pending)
                {
                    if(read.liveReset!=0) return false;
                    work=Settle(page,read.evidence);
                    read.pending.Add(work);
                }
                _ = read.RetireAsync(work);
            }
            (cursor,position)=(page.Cursor,page.Position);
            return true;
        }

        private async Task<bool> ResetAsync(ChangePage page)
        {
            read.RestartEvidence(side.Side);
            await read.queue.LoseCoverage(read.pair,side.Side,page,read.store,read.ct);
            (cursor,position)=(page.Cursor,page.Position);
            if(through is {} previous)
            {
                // A reset is not read-through. Capture the new finite target before resuming from its verified base.
                var fresh=await AutoSync.TargetAsync(side,token);
                through=side.Side==Side.Local ? (fresh.Position,previous.Dropbox) : (previous.Local,fresh.Cursor);
                return !((side.Side==Side.Local ? fresh.Position==null : fresh.Cursor==null) && !BeginLive());
            }
            // Held callbacks can need later input, and a catch-up source still reading has not had its attempt. Only yield a continuous reader at a drained reset.
            lock(read.pending)
            {
                if(read.pending.Count!=0 || Volatile.Read(ref read.liveSources)==1) return true;
                Volatile.Write(ref read.liveReset,1);
            }
            read.stop.Cancel();
            return false;
        }

        // Each source goes live at its own target, so one source's long catch-up never stops the other; the attempt follows the second.
        private bool BeginLive()
        {
            if(live) {through=null;return true;} // a resumed live source returns to its live read
            if(!read.continueLive) return false;
            through=null; live=true;
            if(Interlocked.Increment(ref read.liveSources)==2) read.attempted!();
            return true;
        }

        private async Task Settle(ChangePage page,AutoSync.ReadEvidence interval)
        {
            try { await AutoSync.ApplyRegisteredPage(read.pair,read.settings,read.events,read.paths,read.queue,side.Side,page,read.local,read.dropbox,read.store,token,interval,read.proofNow,read.Abort); }
            catch(Exception error) {read.Abort(error);throw;}
        }
    }
}
