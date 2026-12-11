using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

internal static class RemoteFeedChecks
{
    public static async Task Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var account = new FakeDropbox(TimeProvider.System);
            var pair = await RepairChecks.Bound(dir.FullName, account);
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            var scope = new PathScope(pair, DriveType.Fixed);
            const string folder = ".~archive", file = "~$draft";
            var folderFacts = account.User.CreateFolder("/Parent/" + folder);
            var fileFacts = account.User.Create("/Parent/" + file, [1]);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(folder, folderFacts), new(file, fileFacts)], null, default);
            var local = new LocalFacts(true, 1, 0, 0);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(folder, local)], null, default);
            var tracked = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Single();
            await db.Base.RecordAsync(pair.Id, [new(tracked, RecordKind.Synced, local, folderFacts, null, null, 0)], default);
            var cursor = account.Snapshot(pair.RemoteRoot).Cursor;
            account.User.Delete("/Parent/" + folder); account.User.Delete("/Parent/" + file);
            account.User.CreateFolder("/Parent/first"); account.User.CreateFolder("/Parent/second");
            using var stop = new CancellationTokenSource();
            int wakes=0; var slot=PairActivitySlot.Current.Value=new(()=>Interlocked.Increment(ref wakes)); bool sawScan=false;
            var pages=System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource>();
            var reader=new PairLoopChecks.Reader(account,async (at,ct)=>{
                var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await pages.Writer.WriteAsync(resume,ct); await resume.Task.WaitAsync(ct); return await account.ContinueAsync(at,ct);
            });
            var feed=new RemoteFeed.RemoteFeed(pair,()=>scope,reader,db.Observed);
            var terminal = account.Snapshot(pair.RemoteRoot).Cursor;
            int afterRows=0;
            var run = feed.RunAsync(cursor, () => {
                lock(slot) { sawScan|=slot.RemoteReadToken!=0 && slot.ListingOrdinal>0; afterRows=wakes; }
                if (feed.CompletedCursor is { } published) Check.Require(published == terminal, "Published a partial Dropbox listing");
            }, stop.Token);
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                // Four changes after the cursor, one entry per fixture page. Inspect each page before it returns.
                for(int page=1;page<=4;page++) {
                    var resume=await pages.Reader.ReadAsync(timeout.Token);
                    Check.Require(wakes==afterRows+1 && slot.Read() is {Kind:PairActivityKind.CheckRemote} scan && scan.DropboxPage==page,"Displayed page did not publish once");
                    afterRows=wakes; resume.SetResult();
                }
                while (!feed.CaughtUp) { timeout.Token.ThrowIfCancellationRequested(); if (run.IsCompleted) await run; await Task.Yield(); }
                using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while(true) { lock(slot) if(slot.RemoteReadToken==0) break; wait.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
                lock(slot) Check.Require(sawScan,"The drain had no active scan");
                Check.Require(feed.CompletedCursor == terminal && await db.Observed.RemoteCursorAsync(pair.Id, default) == terminal, "Terminal page cursor missing");
                var due = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch;
                Check.Require(due.Rows.Any(r => r.Path == folder && r.Local == local && r.Remote == null && r.Base?.IsFolder == true) && due.Rows.All(r => r.Path != file), "A kind-less tombstone must clear a tracked folder, not schedule an ignored file");
                Check.Require(due.Rows.Where(r => r.Path != folder).Select(r => r.Path).Order().SequenceEqual(new[]{"first", "second"}), "Paged feed lost a relative path");
            }
            finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) {} }
        }
        finally { dir.Delete(true); }
    }
}
