using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Loop;

namespace SyncShark.Core.Tests.LocalFeed;

internal static partial class VolumeFeedChecks
{
    private sealed class ReplayJournal(JournalPosition head, NtfsUsnPage page, ulong first=0) : IVolumeJournal
    {
        internal readonly List<(JournalPosition Start,JournalPosition? End)> Reads=[];
        internal readonly Queue<NtfsUsnPage> Failures=new(); // Answers the first reads.
        internal JournalPosition? Grown; // The journal's end after the first failure.
        internal TaskCompletionSource NextRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (ulong,JournalPosition) Retained(string root) => (first,head);
        public async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads.Add((from,end));
            if(Failures.TryDequeue(out var failure)) { head=Grown ?? head; return failure; }
            // Detaching another pair can interrupt the read before this page is applied.
            if(Reads.Count==1 || from.NextUsn<page.ConsumedNextUsn) return page;
            NextRead.TrySetResult();
            await Task.Delay(Timeout.Infinite,ct);
            throw new InvalidOperationException();
        }
    }

    // A journal that still holds all its records and ends at this head. A reader that has read all of it waits there until it is stopped.
    private abstract class FixedJournal(JournalPosition head) : IVolumeJournal
    {
        protected JournalPosition Head => head;
        internal readonly TaskCompletionSource Ended=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (ulong,JournalPosition) Retained(string root) => (0,head);
        public abstract Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct);
        protected Task WaitAtEnd(CancellationToken ct) { Ended.TrySetResult(); return Task.Delay(Timeout.Infinite,ct); }
    }

    private sealed class HeldRead(JournalPosition head) : FixedJournal(head)
    {
        internal int Starts;
        internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously), Go=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            if(end==null) await WaitAtEnd(ct);
            Starts++; Entered.TrySetResult();
            await Go.Task.WaitAsync(ct);
            return new(NtfsUsnPageStatus.Complete,Head.NextUsn,null,[]);
        }
    }

    // A pair that waits to be attached is detached after each failed start: the reading for the attached pair goes on and does not start again.
    private static async Task DetachedStranger(CancellationToken ct)
    {
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        using var pc=new Convergence.PcUser(); var pair=LocalWalkChecks.Pair(pc.Root);
        var journal=new HeldRead(head); var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
        await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(_,_)=>throw new InvalidDataException(),ct);
        async Task Read()
        {
            await journal.Entered.Task.WaitAsync(ct);
            feed.Detach("not attached");
            journal.Go.SetResult();
            await journal.Ended.Task.WaitAsync(ct);
        }
        await RunUntil(feed,Read(),ct);
        Check.Require(journal.Starts==1 && feed.CaughtUp(pair.Id,head),$"Detaching a pair that was not attached started the reading again: {journal.Starts} starts");
    }

    internal static async Task MatchedActivity(CancellationToken ct)
    {
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        using var pc=new Convergence.PcUser(); var pair=LocalWalkChecks.Pair(pc.Root);
        var parent=LocalWalk.Expected(pair.Roots!).FileId;
        var leaf=Guid.NewGuid().ToString("N");
        const string mixed="é-e\u0301";
        var path=pc.At(mixed); File.WriteAllText(path,"original");
        var id=LocalStat.Read(path)!.FileId;
        File.AppendAllText(path," edit");
        foreach(var matches in new[]{false,true})
        {
            UsnRecord deletion=new(parent^1,matches ? parent : parent^2,start.NextUsn,0x200,0,leaf);
            var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,
                matches ? [deletion,new(unchecked((ulong)id),parent,start.NextUsn+1,0x80000002,0,mixed)] : [deletion])); // DATA_EXTEND | CLOSE
            var store=new Recorder();
            if(matches) store.Known[id]=[PathNames.Composed(mixed)];
            await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            List<long> tokens=[]; PairActivitySlot slot=null!;
            PairActivitySlot.Current.Value=slot=new(()=>tokens.Add(slot.LocalReadToken));
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(_,_)=>throw new InvalidDataException(),ct);
            await RunUntil(feed,journal.NextRead.Task,ct);
            Check.Require(feed.CaughtUp(pair.Id,head),"The reader must advance past the page");
            if(matches) Check.Require(store.Seen[pair.Id].Any(row=>row.Key==mixed && row.Value is {} facts && facts==LocalStat.Read(path)),
                "A stored composed name hid the edited file's journal spelling");
            Check.Require(matches ? tokens.Count>=2 && tokens[0]>0 && tokens[^1]==0 : tokens.Count==0,
                $"Unexpected journal activity (matching: {matches}): [{string.Join(',',tokens)}]");
        }
    }

    // Runs the reader until this has come, then stops it.
    private static async Task RunUntil(VolumeFeed feed,Task reached,CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct); var running=feed.RunAsync(stop.Token);
        try { await reached.WaitAsync(ct); }
        finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    // A rename that Windows reports without the new name, to a name that an ordinary path would shorten, on the pair's own files and in a folder.
    private static async Task UnnamedRename(Func<Convergence.PcUser,string> root,CancellationToken ct)
    {
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        using var pc=new Convergence.PcUser(); var pair=LocalWalkChecks.Pair(root(pc));
        var rootId=LocalWalk.Expected(pair.Roots!).FileId;
        var folder=Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"folder")).FullName; var folderId=LocalStat.Read(folder)!.FileId;
        foreach(var (parent,parentId) in new[]{("",rootId),("folder/",unchecked((ulong)folderId))})
        foreach(var name in new[]{"a.","a "})
        {
            var exact=@"\\?\"+Path.Join(pair.LocalRoot,parent.Replace('/','\\'),name); File.WriteAllText(exact,"original");
            try
            {
                var facts=LocalStat.Read(exact)!;
                var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,
                    [new(unchecked((ulong)facts.FileId),parentId,start.NextUsn,0x2000,0,null)])); // USN_REASON_RENAME_NEW_NAME
                var store=new Recorder(); store.Known[facts.FileId]=[parent+"a"]; store.Known[folderId]=["folder"];
                await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
                await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(cause,_)=>throw new InvalidDataException(cause),ct);
                await RunUntil(feed,journal.NextRead.Task,ct);
                var rows=store.Seen[pair.Id];
                Check.Require(rows.Count==2 && rows[parent+"a"]==null && rows.GetValueOrDefault(parent+name)==facts,
                    $"A rename to '{parent}{name}' without its name was read as [{string.Join(", ",rows.Select(r=>$"{r.Key}={r.Value?.FileId}"))}]");
            }
            finally { File.Delete(exact); }
        }
    }

    // Reads of a few records each, from any position.
    private sealed class ShortReads(JournalPosition head, UsnRecord[] records, int count) : FixedJournal(head)
    {
        internal readonly List<ulong> Starts=[];
        public override async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Starts.Add(from.NextUsn);
            var left=records.Where(r=>r.Usn>=from.NextUsn).ToArray();
            // A reader that does not move on would read one position for ever.
            if(end==null || Starts.Count>records.Length+1) await WaitAtEnd(ct);
            return new(NtfsUsnPageStatus.Complete,left.Length>count ? left[count].Usn : Head.NextUsn,null,[.. left.Take(count)]);
        }
    }

    // The records of another file stand between the halves of a rename. A read ends before the old name whose new name it lacks; one that starts with it moves on.
    private static async Task RenameHalves(CancellationToken ct)
    {
        const ulong first=128;
        JournalPosition start=new(7,first), head=start with {NextUsn=256};
        using var pc=new Convergence.PcUser(); var pair=LocalWalkChecks.Pair(pc.Root);
        var root=LocalWalk.Expected(pair.Roots!).FileId; ulong renamed=root^1, other=root^2;
        UsnRecord[] records=[new(other,root,first,0x80000002,0,"other"),new(renamed,root,first+1,0x1000,0,"old"),new(other,root,first+2,0x80000002,0,"other"),new(renamed,root,first+3,0x2000,0,"new")]; // DATA_EXTEND | CLOSE
        foreach(var (count,expected) in new (int,ulong[])[]{(1,[first,first+1,first+2,first+3,256]),(2,[first,first+1,first+3,256]),(3,[first,first+1,256]),(4,[first,256])})
        {
            var journal=new ShortReads(head,records,count); var store=new Recorder();
            await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(cause,_)=>throw new InvalidDataException(cause),ct);
            await RunUntil(feed,journal.Ended.Task,ct);
            Check.Require(journal.Starts.SequenceEqual(expected),$"Reads of {count} records started at {string.Join(", ",journal.Starts)}");
            // The attachment saves the start; each read saves where the next one begins.
            Check.Require(store.Saves.Select(s=>s.Position!.NextUsn).SequenceEqual(expected),$"Reads of {count} records saved {string.Join(", ",store.Saves.Select(s=>s.Position?.NextUsn))}");
            Check.Require(new[]{"old","new","other"}.All(store.Seen[pair.Id].ContainsKey),"A name of the page was not looked at");
        }
    }

    private static async Task SavedPositions(CancellationToken ct)
    {
        using var pc=new Convergence.PcUser(); var (pair,cloud)=await RepairChecks.Bound(pc);
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),ct);
        await db.Pairs.AddAsync(pair,ct);
        JournalPosition head=new(7,256), ahead=head with {NextUsn=head.NextUsn+1};
        await db.Observed.ApplyLocalAsync(pair.Id,[],ahead,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,ct);
        var repair=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log=new RepairChecks.Log(line=>{ if(line.Split(LogLine.FieldSeparator) is [_,nameof(PairLoop.RequestRepair),_,var cause,..]) repair.TrySetResult(cause); });
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[]),first:128);
        await using var volume=new VolumeFeed(pair.LocalRoot,db.Observed,log,journal);
        var loop=new PairLoop(pair,db,volume,Convergence.PcUser.Device(),_ => new((cloud, cloud)),SettingsParser.Load(),log,TimeProvider.System);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run=loop.RunAsync(stop.Token);
        try
        {
            while(!loop.Status.ObservationAttached && !run.IsCompleted) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            var errors=new Dictionary<string,string>();
            foreach(var (id,start) in new[]{("expired",new JournalPosition(7,127)),("changed",ahead with {JournalId=8}),("valid",new JournalPosition(7,128))})
            {
                var peer=pair with {Id=id,Name=id}; await db.Pairs.AddAsync(peer,ct);
                await volume.AttachAsync(peer,()=>new(peer,DriveType.Fixed),start,()=>{},(cause,_)=>errors.Add(id,cause),ct);
            }
            _=volume.RunAsync(stop.Token);
            await Task.WhenAny(run,repair.Task).WaitAsync(ct);
            Check.Require(!repair.Task.IsCompleted,"A restored drive started Repair");
            await run;
            Check.Require(db.Pairs.Find(pair.Id)?.LastError==nameof(TextKey.FailDriveRestored) && await db.Observed.LocalCursorAsync(pair.Id,ct)==ahead,
                "The restored pair must stop with its notice and original position");
            await journal.NextRead.Task.WaitAsync(ct);
            Check.Require(volume.CaughtUp("valid",head) && errors.Count==2 && errors["expired"]==nameof(NtfsUsnPageStatus.HistoryLost) &&
                errors["changed"]==nameof(NtfsUsnPageStatus.JournalChanged),"Only genuine history loss should request Repair; the valid reader must advance");
            var expired=db.Pairs.Find("expired")!;
            await db.Observed.ApplyRemoteAsync(expired.Id,[],cloud.Snapshot(expired.RemoteRoot).Cursor,ct);
            run=new PairLoop(expired,db,volume,Convergence.PcUser.Device(),_ => new((cloud, cloud)),SettingsParser.Load(),log,TimeProvider.System).RunAsync(stop.Token);
            Check.Require(await repair.Task.WaitAsync(ct)==Text.Get(TextKey.RepairCauseDetail,(TextArg.Reason,errors["expired"]),(TextArg.Value,"")),
                "A saved position below the journal window must start Repair for lost history");
        }
        finally { stop.Cancel(); try { await run; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    private static async Task WaitForAttachment(PairLoop loop, Task run, CancellationToken ct)
    {
        while (!loop.Status.ObservationAttached)
        {
            ct.ThrowIfCancellationRequested();
            if (run.IsCompleted) await run;
            await Task.Yield();
        }
    }

    private static async Task BindingRetry(CancellationToken ct, bool foreign)
    {
        var clock=new FakeTimeProvider(); using var pc=new Convergence.PcUser(clock);
        var (pair,cloud)=await RepairChecks.Bound(pc); var root=pair.LocalRoot;
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),ct,clock); await db.Pairs.AddAsync(pair,ct);
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        var parent=LocalWalk.Expected(pair.Roots!).FileId;
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[new(parent^1,parent,start.NextUsn,0x200,0,"item")]));
        await db.Observed.ApplyLocalAsync(pair.Id,[],start,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,ct);
        var reader=new PairLoopChecks.Reader(cloud);
        int repairs=0;
        var lines=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log=new RepairChecks.Log(line=>{ lines.Enqueue(line); if(line.Split(LogLine.FieldSeparator)[1]==nameof(PairLoop.RequestRepair)) Interlocked.Increment(ref repairs); });
        await using var volume=new VolumeFeed(root,db.Observed,log,journal);
        int starts=0;
        var loop=new PairLoop(pair,db,volume,Convergence.PcUser.Device(),_ => new((reader, cloud)),SettingsParser.Load(),log,clock,
            ()=>(true,++starts==1 || !foreign),(_,_)=>Task.CompletedTask);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run=loop.RunAsync(stop.Token);
        try
        {
            await WaitForAttachment(loop, run, ct);
            // A missing path fails the query, but only the original, unregistered root reaches it during replay.
            var moved=pc.At("moved"); Directory.Move(root,moved);
            var status=CloudFiles.ReadRootInfo(root,out _,out _);
            try { CloudFiles.Binding(root,pair.Id); throw new InvalidOperationException("Expected a failed ownership query"); }
            catch(Exception e) when(status<0 && e.HResult==status) { }
            Directory.Move(moved,root);
            status=CloudFiles.ReadRootInfo(root,out _,out _);
            var pump=volume.RunAsync(stop.Token); var until=RepairChecks.Until(pump,run,ct);
            await until(()=>loop.Status.Phase==PairPhase.Repairing || loop.Activity?.Kind==PairActivityKind.WaitForRetry || starts>1);
            Check.Require(repairs==0 && reader.Calls[nameof(reader.ListAsync)]==0 && starts==1 && await db.Observed.LocalCursorAsync(pair.Id,ct)==start &&
                lines.Any(l=>l.Contains(Text.Get(TextKey.RepairCauseDetail,(TextArg.Reason,nameof(CloudFiles.Binding)),(TextArg.Value,status.ToString(System.Globalization.CultureInfo.InvariantCulture))),StringComparison.Ordinal)),
                "Failed ownership query did not hold the page on session backoff, or the log does not name it");
            Check.Require(loop.Activity?.WaitReason==Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,root),(TextArg.Message,"")).TrimEnd(),$"Home shows \"{loop.Activity?.WaitReason}\"");
            File.WriteAllText(Path.Combine(root,"item"),"returned");
            await until(clock.AdvanceToNextTimer);
            if(foreign) await run.WaitAsync(ct); else await journal.NextRead.Task.WaitAsync(ct);
            Check.Require(repairs==0 && reader.Calls[nameof(reader.ListAsync)]==0 && starts==2 && (foreign
                ? db.Pairs.Find(pair.Id)?.LastError==nameof(TextKey.OnlineOnlyForeignRoot) && journal.Reads.Count==1
                : journal.Reads is [var first,var second,..] && first.Start==start && second.Start==start && volume.CaughtUp(pair.Id,head)) &&
                await db.Observed.LocalCursorAsync(pair.Id,ct)==(foreign ? start : head),"Expected replay or the foreign-owner stop, without Repair");
        }
        finally { stop.Cancel(); try { await run; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    private static async Task RootPages(CancellationToken ct, bool replaced)
    {
        using var pc = new Convergence.PcUser();
        var (pair, root) = PairIn(pc);
        var peer = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("peer")).FullName) with { Id = "peer" };
        var other = LocalWalk.Expected(peer.Roots!).FileId;
        JournalPosition start = new(7, 128), head = start with { NextUsn = 256 };
        UsnRecord self = new(root, 0, start.NextUsn, 0x1000, FileAttributes.Directory, null);
        var original = pc.At("pair/file"); File.WriteAllText(original, "fixture");
        UsnRecord file = new(unchecked((ulong)LocalStat.Read(original)!.FileId), root, start.NextUsn, 0x200, 0, "file");
        File.Delete(original);
        var removed = Directory.CreateDirectory(pc.At("pair/folder"));
        File.WriteAllText(Path.Combine(removed.FullName, "child"), "fixture");
        UsnRecord folder = new(DriveIdentity.Read(removed.FullName).Identity.FileId, root, start.NextUsn, 0x200, FileAttributes.Directory, "folder");
        removed.Delete(true);
        var substitute = Directory.CreateDirectory(pc.At("substitute")).FullName;
        foreach (var path in new[] { pair.LocalRoot, substitute })
        {
            var arrived = Directory.CreateDirectory(Path.Combine(path, "arrived"));
            File.WriteAllText(Path.Combine(arrived.FullName, "child"), "fixture");
        }

        var arrival = folder with { FileId = DriveIdentity.Read(pc.At("pair/arrived")).Identity.FileId, Reason = 0x2000, Name = "arrived" };
        async Task<Dictionary<string,LocalFacts?>> Replay(UsnRecord[] records, bool stopsPair = true, bool returned = false, bool removeRoot = false)
        {
            // A peer starts earlier, so a stale self record can appear on the shared page.
            var peerChange = file with { ParentId = other, Name = "deleted" };
            var journal = new ReplayJournal(head, new(NtfsUsnPageStatus.Complete, head.NextUsn, null,
                records.Length == 0 ? [] : [.. records, peerChange]));
            var store = new Recorder();
            var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var feed = new VolumeFeed(pair.LocalRoot, store, new RepairChecks.Log(_ => stalled.TrySetResult()), journal);
            List<(string Id, string Cause, int? Native)> stops = [];
            int changes = 0;
            foreach (var member in new[] { pair, peer })
                await feed.AttachAsync(member, () => new(member, DriveType.Fixed), member == pair ? start : start with { NextUsn = start.NextUsn - 1 },
                    () => { if (member == pair) changes++; }, (cause, native) => stops.Add((member.Id, cause, native)), ct,
                    stillLinked: member == pair && replaced && !returned ? () => CloudFiles.Binding(member.LocalRoot, member.Id) == true : null);
            var reached = feed.ReachedAsync(pair.Id, head);
            if (removeRoot) Directory.Delete(pair.LocalRoot, true);
            else Directory.Move(pair.LocalRoot, pc.At("away"));
            if (returned) Directory.Move(pc.At("away"), pair.LocalRoot);
            else if (replaced) Directory.Move(substitute, pair.LocalRoot);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pump = feed.RunAsync(stop.Token);
            try
            {
                await Task.WhenAny(stalled.Task, journal.NextRead.Task, pump).WaitAsync(ct);
                Check.Require(reached.IsCompletedSuccessfully, "Page waiter was not released before pump shutdown");
            }
            finally
            {
                stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                if (!returned && !removeRoot)
                {
                    if (replaced) Directory.Move(pair.LocalRoot, substitute);
                    Directory.Move(pc.At("away"), pair.LocalRoot);
                }
            }
            var rows = store.Seen[pair.Id];
            var expected = replaced ? nameof(TextKey.FailRootChanged) : nameof(TextKey.LocalRootMissing);
            Check.Require(!stalled.Task.IsCompleted && feed.CaughtUp(peer.Id, head) &&
                (records.Length == 0 || store.Seen[peer.Id].ContainsKey("deleted")), "A root check stalled its peer or waiter");
            Check.Require(stopsPair ? stops.SequenceEqual([(pair.Id, expected, (int?)null)]) && !feed.CaughtUp(pair.Id, head) && rows.Count == 0
                : stops.Count == 0 && feed.CaughtUp(pair.Id, head), $"Unexpected root outcome: {string.Join(",", records.Select(r => r.Name))}");
            var saves = store.Saves.Where(s => s.Pair == pair.Id);
            Check.Require(rows.Count == 0 ? saves.Single().Position == start && changes == 0 : saves.Last().Position == head && changes > 0,
                "The page published a partial change or missed its cursor");
            if (stopsPair && records.Contains(self))
                Check.Require(!store.Lookups.Keys.Any(k => k.Pair == pair.Id), "Root record checked after child placement");
            return rows;
        }

        await Replay([file with { Name = null }]); // Existing identity lookup of an unnamed child.
        await Replay([self]);
        await Replay([self with { Name = "pair" }]);
        await Replay([file, self, self with { Name = "pair" }, folder]);
        await Replay([file]);
        await Replay([folder]);
        await Replay([file, folder, arrival]);
        await Replay([], stopsPair: false);
        Check.Require((await Replay([self with { Usn = start.NextUsn - 1 }, self with { Reason = 0 }], stopsPair: false)).Count == 0, "An ineligible record was published");
        // Where a named child is now is asked by its number, below the pair's own root.
        Check.Require((await Replay([file with { Name = Path.GetFileName(StageNames.For(pair)) }], stopsPair: false, returned: true)).Count == 0, "A filtered record was published");
        Check.Require((await Replay([self], stopsPair: false, returned: true)).Count == 0, "Root became its own child");
        var absent = await Replay([file, folder], stopsPair: false, returned: true);
        Check.Require(absent["file"] == null && absent["folder"] == null, "An intact root blocked ordinary deletions");
        var deleted = await Replay([self, file, folder, arrival], stopsPair: false, returned: true);
        Check.Require(deleted["file"] == null && deleted["folder"] == null && deleted["arrived/child"] is { Size: > 0 },
            "A returned root must allow genuine deletions and arrivals");
        if (!replaced)
        {
            await Replay([file, folder], removeRoot: true); // Child deletions can precede the root record by pages.
            return;
        }
        var present = pc.At("pair/file");
        File.WriteAllText(present, "recreated");
        Check.Require((await Replay([file], stopsPair: false, returned: true))["file"] == LocalStat.Read(present), "A delete bit is not an absence");
        var acl = TestDoubles.AclFixture.Deny(present, TestDoubles.AclFixture.MetadataAccess);
        try { Check.Require((await Replay([file], stopsPair: false, returned: true))["file"] is { Size: < 0 }, "Unread is not absent"); }
        finally { TestDoubles.AclFixture.Restore(present, acl); }
    }

    // Renaming an ancestor need not produce a record for the root itself.
    private static async Task MovedParent(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var cloud = new FakeDropbox(clock);
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("parent/pair")).FullName, cloud);
        var path = Path.Combine(pair.LocalRoot, "item"); File.WriteAllBytes(path, [1]);
        var local = LocalStat.Read(path)!;
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        var key = PathNames.Key("item");
        JournalPosition start = new(7, 128), head = start with { NextUsn = 256 };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct, clock);
        await db.Pairs.AddAsync(pair, ct);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", local)], start, ct);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, ct);
        await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, key)!, RecordKind.Synced, local, remote, null, null, 0)], ct);
        var baseline = db.Pairs.Find(pair.Id, key);
        var journal = new ReplayJournal(head, new(NtfsUsnPageStatus.Complete, head.NextUsn, null,
            [new(unchecked((ulong)local.FileId), LocalWalk.Expected(pair.Roots!).FileId, start.NextUsn, 0x80000001, 0, "item")])); // DATA_OVERWRITE | CLOSE
        var reader = new PairLoopChecks.Reader(cloud);
        int repairs = 0;
        var log = new RepairChecks.Log(line => {
            if (line.Split(LogLine.FieldSeparator)[1] is nameof(PairLoop.RequestRepair) or nameof(TextKey.StageRepair))
                Interlocked.Increment(ref repairs);
        });
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log, journal);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = loop.RunAsync(stop.Token);
        try
        {
            await WaitForAttachment(loop, run, ct);
            Directory.Move(pc.At("parent"), pc.At("away"));
            File.WriteAllBytes(pc.At("away/pair/item"), [2, 3]);
            var until = RepairChecks.Until(volume.RunAsync(stop.Token), run, ct);
            await until(() => loop.Activity?.Kind == PairActivityKind.WaitForRetry || journal.NextRead.Task.IsCompleted);
            Check.Require(db.Pairs.Find(pair.Id)?.LastError == nameof(TextKey.LocalRootMissing), "A content event became a false deletion");
            var firstWait = loop.Activity?.RetryAtUtc;
            await until(clock.AdvanceToNextTimer);
            await until(() => loop.Activity?.RetryAtUtc is {} next && next != firstWait);
            Check.Require(!loop.Status.ObservationAttached && db.Pairs.Find(pair.Id, key) == baseline &&
                cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts == remote && await db.Observed.LocalCursorAsync(pair.Id, ct) == start,
                "A failed admission changed the saved agreement, cloud file or cursor");
            Directory.Move(pc.At("away"), pc.At("parent"));
            await until(clock.AdvanceToNextTimer);
            await journal.NextRead.Task.WaitAsync(ct);
            await until(() => db.Pairs.Find(pair.Id, key)?.Base?.LocalSize == 2);
            using var hash = cloud.NewHash(); hash.Append([2, 3]);
            Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts?.Hash == hash.Finish() &&
                db.Pairs.Find(pair.Id)?.LastError == null && journal.Reads is [var first, var replay, ..] &&
                first.Start == start && replay.Start == start && volume.CaughtUp(pair.Id, head), "The original root did not replay the edited file");
            cloud.User.Create(pair.RemoteRoot + "/next", [4]);
            await until(() => db.Pairs.Find(pair.Id, PathNames.Key("next"))?.Base != null);
            Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, "next")).SequenceEqual(new byte[] { 4 }) &&
                repairs == 0 && reader.Calls[nameof(reader.ListAsync)] == 0 && db.Pairs.RepairOwed(pair.Id) == null,
                "Resuming observation must keep syncing without Repair or a new listing");
        }
        finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }

    // The host keeps one feed for a volume while its pairs' sessions start and end.
    private static async Task FaultInEachSession(PairDef pair,JournalPosition start,JournalPosition head,CancellationToken ct)
    {
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[]));
        var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
        var repair=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running=feed.RunAsync(stop.Token);
        try
        {
            for(var session=0;session<2;session++)
            {
                feed.Detach(pair.Id);
                journal.NextRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
                journal.Failures.Enqueue(new(NtfsUsnPageStatus.Unavailable,start.NextUsn,null));
                // A page without this pair's changes leaves its saved position where it was.
                var saved=store.Saves.LastOrDefault().Position ?? start;
                await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),saved,()=>{},(_,_)=>repair.TrySetResult(),ct);
                await Task.WhenAny(journal.NextRead.Task,repair.Task,running).WaitAsync(ct);
                Check.Require(!repair.Task.IsCompleted && feed.CaughtUp(pair.Id,head),$"A first failure started Repair or stopped the reader (session {session})");
            }
        }
        finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
        (JournalPosition,JournalPosition?) interval=(start,head), wait=(head,null);
        Check.Require(journal.Reads.SequenceEqual([interval,interval,wait,interval,interval,wait]),$"Each session must fail once and read again: {string.Join(',',journal.Reads)}");
    }

    // Attaches the pair and a second one that is up to date, and runs the feed until the journal waits, both asked for Repair or the reader ended.
    private static async Task<List<string>> RepairedPairs(VolumeFeed feed,ReplayJournal journal,PairDef pair,JournalPosition start,JournalPosition head,Action changed,CancellationToken ct)
    {
        List<string> repaired=[];
        var bothRepaired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach(var (member,cursor) in new[]{(pair,start),(pair with {Id="current"},head)})
            await feed.AttachAsync(member,()=>new(member,DriveType.Fixed),cursor,changed,(_,_)=>{
                repaired.Add(member.Id); if(repaired.Count==2) bothRepaired.TrySetResult();
            },ct);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running=feed.RunAsync(stop.Token);
        try { await Task.WhenAny(journal.NextRead.Task,bothRepaired.Task,running).WaitAsync(ct); }
        finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
        return repaired;
    }

    private static async Task FaultWhileJournalGrows(PairDef pair,JournalPosition start,JournalPosition head,CancellationToken ct)
    {
        var grown=head with {NextUsn=head.NextUsn+128};
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,grown.NextUsn,null,[])) { Grown=grown };
        for(var i=0;i<2;i++) journal.Failures.Enqueue(new(NtfsUsnPageStatus.Unavailable,start.NextUsn,null));
        var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
        var repaired=await RepairedPairs(feed,journal,pair,start,head,()=>{},ct);
        Check.Require(repaired.SequenceEqual([pair.Id]) && feed.CaughtUp("current",grown),
            $"A pair that was up to date at the first failure must read its own changes, not Repair: {string.Join(',',repaired)}");
        Check.Require(journal.Reads.SequenceEqual([(start,head),(start,grown),(head,grown),(grown,null)]),$"Unexpected reads: {string.Join(',',journal.Reads)}");
    }

    // A page-by-page journal: each page is served at its first record's USN, and the read after the last page waits at the head.
    private sealed class PagesJournal(JournalPosition head, UsnRecord[][] pages, Action<int>? beforeRead = null) : FixedJournal(head)
    {
        public override async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(end==null) await WaitAtEnd(ct);
            var index=Array.FindIndex(pages,page=>page[0].Usn==from.NextUsn);
            if(index<0) throw new InvalidDataException($"No page starts at {from.NextUsn}");
            beforeRead?.Invoke(index);
            return new(NtfsUsnPageStatus.Complete,index+1<pages.Length ? pages[index+1][0].Usn : Head.NextUsn,null,pages[index]);
        }
    }

    private static async Task RunPages(PairDef pair,Recorder store,PagesJournal journal,JournalPosition start,CancellationToken ct)
    {
        await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
        await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(cause,_)=>throw new InvalidDataException(cause),ct);
        await RunUntil(feed,journal.Ended.Task,ct);
    }

    private static Dictionary<string,LocalFacts?> Rows(Recorder store,string pairId)
    {
        var rows=store.Seen.GetValueOrDefault(pairId);
        return rows==null ? new(PathNames.Comparer) : new(rows,PathNames.Comparer);
    }

    // A pair at the device's "pair" folder, and that folder's number.
    private static (PairDef Pair,ulong Root) PairIn(Convergence.PcUser pc)
    {
        var pair=LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        return (pair,LocalWalk.Expected(pair.Roots!).FileId);
    }

    // A file is not read on its first write: Create, Extend and Truncate alone leave no row before its Close, which alone stores it, an empty file too.
    private static async Task ClosedFiles(CancellationToken ct)
    {
        // winioctl.h USN_REASON_DATA_EXTEND 0x2, DATA_TRUNCATION 0x4, FILE_CREATE 0x100, CLOSE 0x80000000.
        foreach(var stopped in new[]{false,true})
        {
            using var pc=new Convergence.PcUser();
            var (pair,root)=PairIn(pc);
            var openPath=Path.Combine(pair.LocalRoot,"open"); File.WriteAllText(openPath,"abcdef");
            var emptyPath=Path.Combine(pair.LocalRoot,"empty"); File.WriteAllBytes(emptyPath,[]);
            var otherPath=Path.Combine(pair.LocalRoot,"other"); File.WriteAllText(otherPath,"ok");
            var openId=unchecked((ulong)LocalStat.Read(openPath)!.FileId);
            var emptyId=unchecked((ulong)LocalStat.Read(emptyPath)!.FileId);
            var otherId=unchecked((ulong)LocalStat.Read(otherPath)!.FileId);
            JournalPosition start=new(7,128), head=start with {NextUsn=200};
            UsnRecord[][] pages=[
                [new(openId,root,128,0x100,0,"open")],
                [new(openId,root,129,0x2,0,"open"), new(otherId,root,130,0x80000100,0,"other")],
                [new(openId,root,131,0x4,0,"open"), new(emptyId,root,132,0x80000000,0,"empty")],
                [new(openId,root,133,0x80000000,0,"open")]];
            var store=new Recorder();
            var before=new List<Dictionary<string,LocalFacts?>>();
            var openLookups=new List<int>();
            void Snapshot(int _) { before.Add(Rows(store,pair.Id)); openLookups.Add(store.Lookups.GetValueOrDefault((pair.Id,(long)openId))); }
            var first=head with {NextUsn=131};
            if(!stopped) await RunPages(pair,store,new PagesJournal(head,pages,Snapshot),start,ct);
            else
            {
                await RunPages(pair,store,new PagesJournal(first,[pages[0],pages[1]],Snapshot),start,ct);
                Check.Require(store.Saves.Last().Position==first,$"A stop before the close saved the wrong position: {store.Saves.Last().Position}");
                await RunPages(pair,store,new PagesJournal(head,[pages[2],pages[3]],Snapshot),first,ct);
            }
            var rows=Rows(store,pair.Id);
            Check.Require(before.Count==4 && before.Take(3).All(r=>!r.ContainsKey("open")) && openLookups.Take(4).All(n=>n==0) && store.Lookups.GetValueOrDefault((pair.Id,(long)openId))==1,
                $"An open file was read before its Close (stopped: {stopped}): looks {string.Join(",",openLookups)}, lookups {store.Lookups.GetValueOrDefault((pair.Id,(long)openId))}");
            Check.Require(before[2].GetValueOrDefault("other")==LocalStat.Read(otherPath) && before[2].GetValueOrDefault("empty")==null && before[3].GetValueOrDefault("empty")==LocalStat.Read(emptyPath),
                $"Another file did not go on meanwhile (stopped: {stopped})");
            Check.Require(rows.GetValueOrDefault("open")==LocalStat.Read(openPath) && rows.GetValueOrDefault("empty")==LocalStat.Read(emptyPath) && rows.GetValueOrDefault("other")==LocalStat.Read(otherPath),
                $"The Close did not store the file or the empty file (stopped: {stopped}): open={rows.GetValueOrDefault("open")}, empty={rows.GetValueOrDefault("empty")}");
        }
    }

    // A rename, a deletion, a new hard link and a new folder count at once beside an open file's Create and Content, which wait for its Close.
    private static async Task OpenFileBesideSignals(CancellationToken ct)
    {
        using var pc=new Convergence.PcUser();
        var (pair,root)=PairIn(pc);
        var beforePath=Path.Combine(pair.LocalRoot,"before"); File.WriteAllText(beforePath,"old");
        var gonePath=Path.Combine(pair.LocalRoot,"gone"); File.WriteAllText(gonePath,"gone");
        var linkedPath=Path.Combine(pair.LocalRoot,"linked"); File.WriteAllText(linkedPath,"link");
        var writingPath=Path.Combine(pair.LocalRoot,"writing"); File.WriteAllText(writingPath,"partial");
        var beforeId=unchecked((ulong)LocalStat.Read(beforePath)!.FileId);
        var goneId=unchecked((ulong)LocalStat.Read(gonePath)!.FileId);
        var linkedId=unchecked((ulong)LocalStat.Read(linkedPath)!.FileId);
        var writingId=unchecked((ulong)LocalStat.Read(writingPath)!.FileId);
        var store=new Recorder();
        await store.ApplyLocalAsync(pair.Id,[new("before",LocalStat.Read(beforePath)),new("gone",LocalStat.Read(gonePath)),new("linked",LocalStat.Read(linkedPath))],null,default);
        var afterPath=Path.Combine(pair.LocalRoot,"after"); File.Move(beforePath,afterPath);
        File.Delete(gonePath);
        var aliasPath=Path.Combine(pair.LocalRoot,"alias"); IdentityPathsChecks.Link(aliasPath,linkedPath);
        var freshPath=Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"fresh")).FullName;
        var freshId=DriveIdentity.Read(freshPath).Identity.FileId;
        JournalPosition start=new(7,128), head=start with {NextUsn=200};
        UsnRecord[] records=[
            new(writingId,root,128,0x100,0,"writing"), // USN_REASON_FILE_CREATE without CLOSE
            new(writingId,root,129,0x2,0,"writing"), // USN_REASON_DATA_EXTEND without CLOSE
            new(beforeId,root,130,0x1000,0,"before"), // USN_REASON_RENAME_OLD_NAME
            new(beforeId,root,131,0x2000,0,"after"), // USN_REASON_RENAME_NEW_NAME
            new(goneId,root,132,0x200,0,"gone"), // USN_REASON_FILE_DELETE
            new(linkedId,root,133,0x10000,0,"alias"), // USN_REASON_HARD_LINK_CHANGE
            new(freshId,root,134,0x100,FileAttributes.Directory,"fresh")]; // USN_REASON_FILE_CREATE of a folder
        await RunPages(pair,store,new PagesJournal(head,[records]),start,ct);
        var rows=Rows(store,pair.Id);
        Check.Require(!rows.ContainsKey("writing") && !store.Lookups.Keys.Any(k=>k.Id==(long)writingId), "An open file was read before its close: " + rows.GetValueOrDefault("writing"));
        Check.Require(rows.TryGetValue("before",out var old) && old==null && rows.GetValueOrDefault("after")==LocalStat.Read(afterPath),
            $"A rename did not count at once: before={rows.GetValueOrDefault("before")}, after={rows.GetValueOrDefault("after")}");
        Check.Require(rows.ContainsKey("gone") && rows["gone"]==null, "A deletion did not count at once: " + rows.GetValueOrDefault("gone"));
        Check.Require(rows.GetValueOrDefault("linked")==LocalStat.Read(linkedPath) && rows.GetValueOrDefault("alias")==LocalStat.Read(aliasPath),
            $"A new hard link did not count at once: linked={rows.GetValueOrDefault("linked")}, alias={rows.GetValueOrDefault("alias")}");
        Check.Require(rows.GetValueOrDefault("fresh") is {IsFolder:true}, "A new folder did not count at once: " + rows.GetValueOrDefault("fresh"));
    }

    // An overwrite of a known file is not read on its Content alone; its Close updates the row.
    private static async Task OverwrittenFile(CancellationToken ct)
    {
        using var pc=new Convergence.PcUser();
        var (pair,root)=PairIn(pc);
        var path=Path.Combine(pair.LocalRoot,"known"); File.WriteAllText(path,"old");
        var id=unchecked((ulong)LocalStat.Read(path)!.FileId);
        var original=LocalStat.Read(path);
        var store=new Recorder();
        await store.ApplyLocalAsync(pair.Id,[new("known",original)],null,default);
        File.WriteAllText(path,"replaced content");
        var replaced=LocalStat.Read(path);
        Check.Require(original!=replaced,"The overwrite did not change the file's facts");
        JournalPosition start=new(7,128), head=start with {NextUsn=200};
        UsnRecord[][] pages=[
            [new(id,root,128,0x1,0,"known")], // USN_REASON_DATA_OVERWRITE
            [new(id,root,129,0x2,0,"known")], // USN_REASON_DATA_EXTEND
            [new(id,root,130,0x4,0,"known")], // USN_REASON_DATA_TRUNCATION
            [new(id,root,131,0x80000000,0,"known")]]; // USN_REASON_CLOSE
        var before=new List<Dictionary<string,LocalFacts?>>();
        await RunPages(pair,store,new PagesJournal(head,pages,index=>before.Add(Rows(store,pair.Id))),start,ct);
        Check.Require(before.Count==4 && before.All(rows=>rows.GetValueOrDefault("known")==original),
            $"The known file's row changed before its Close: {string.Join(" | ", before.Select(rows=>rows.GetValueOrDefault("known")?.Size))}");
        Check.Require(Rows(store,pair.Id).GetValueOrDefault("known")==replaced, "The Close did not update the known file's row: " + Rows(store,pair.Id).GetValueOrDefault("known"));
    }

    internal static async Task ReplayOutcomes(CancellationToken ct)
    {
        await Check.All(
            new(nameof(ClosedFiles), () => ClosedFiles(ct)),
            new(nameof(OpenFileBesideSignals), () => OpenFileBesideSignals(ct)),
            new(nameof(OverwrittenFile), () => OverwrittenFile(ct)));
        await RootPages(ct, false);
        await RootPages(ct, true);
        await MovedParent(ct);
        await SavedPositions(ct);
        await BindingRetry(ct,false);
        await BindingRetry(ct,true);
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        using var pc=new Convergence.PcUser(); var pair=LocalWalkChecks.Pair(pc.Root) with { Id="behind" };
        await FaultInEachSession(pair,start,head,ct);
        await FaultWhileJournalGrows(pair,start,head,ct);
        var parent=LocalWalk.Expected(pair.Roots!).FileId;
        foreach(var (status,tailWait,failures) in new[] {
            (NtfsUsnPageStatus.Unavailable,false,1), (NtfsUsnPageStatus.Unavailable,false,2), (NtfsUsnPageStatus.NoProgress,false,2),
            (NtfsUsnPageStatus.Unavailable,true,1), (NtfsUsnPageStatus.HistoryLost,false,1), (NtfsUsnPageStatus.Complete,false,0) })
        {
            var lost=status==NtfsUsnPageStatus.HistoryLost;
            var twice=failures==2;
            var success=!tailWait && !lost && !twice;
            var leaf=Guid.NewGuid().ToString("N");
            var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,
                [new(parent^1,parent,start.NextUsn,0x200,0,leaf)]));
            for(var i=0;i<failures;i++) journal.Failures.Enqueue(new(status,start.NextUsn,null));
            var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            int changes=0;
            var repaired=await RepairedPairs(feed,journal,pair,tailWait ? head : start,head,()=>changes++,ct);
            string[] expected=lost ? [pair.Id,"current"] : twice ? [pair.Id] : [];
            Check.Require(repaired.Order().SequenceEqual(expected.Order()),$"Unexpected Repair targets for {status}: {string.Join(',',repaired)}");
            (JournalPosition,JournalPosition?) interval=(start,head), wait=(head,null);
            (JournalPosition,JournalPosition?)[] reads=lost ? [interval] : tailWait ? [wait,wait] : failures==0 ? [interval,wait] : [interval,interval,wait];
            Check.Require(journal.Reads.SequenceEqual(reads),$"A failed interval must be read once more before Repair ({status}, {failures}): {string.Join(',',journal.Reads)}");
            Check.Require(changes==(success ? 1 : 0) && store.Saves.Count==(success ? 3 : 2) &&
                (!success || store.Saves.Last()==(pair.Id,head) && store.Seen[pair.Id].TryGetValue(leaf,out var facts) && facts==null),"Only successful replay may publish the deletion and cursor");
        }
    }
}
