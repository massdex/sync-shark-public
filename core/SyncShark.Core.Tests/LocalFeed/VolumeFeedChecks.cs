using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class VolumeFeedChecks
{
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var journal=new UsnJournal(); var start=journal.Current(dir.FullName);
            var name="probe"; var path=Path.Combine(dir.FullName,name); File.WriteAllText(path,"journal fixture");
            var file=unchecked((ulong)LocalStat.Read(path)!.FileId); var parent=DriveIdentity.Read(dir.FullName).Identity.FileId;
            var end=journal.Current(dir.FullName); var position=start; var found=false;
            while(position.NextUsn<end.NextUsn)
            {
                var page=await journal.ReadAsync(dir.FullName,position,end,SettingsParser.Load().JournalPageBufferBytes,default);
                Check.Require(page.Records is not null && page.ConsumedNextUsn>position.NextUsn && page.ConsumedNextUsn<=end.NextUsn,$"Journal page {page.Status}, native error {page.NativeError}");
                found |= page.Records!.Any(row=>row.FileId==file && row.ParentId==parent && row.Name==name);
                position=position with {NextUsn=page.ConsumedNextUsn};
            }
            Check.Require(found,"Hosted NTFS journal did not return the closed fixture's V2 record");
            var pair=LocalWalkChecks.Pair(dir.FullName); var store=new Recorder();
            await using var feed=new VolumeFeed(dir.FullName,store,store);
            var alias=Path.Combine(dir.FullName,"alias"); IdentityPathsChecks.Link(alias,path);
            store.Known[unchecked((long)file)]=[name,"alias"];
            var cursor=feed.Head();
            foreach(var id in new[]{"one","two"})
            {
                var member=pair with {Id=id}; feed.Attach(member,()=>new(member,DriveType.Fixed),cursor,()=>{},reason=>throw new InvalidDataException(reason),()=>throw new InvalidDataException("Unexpected repair"));
            }
            File.AppendAllText(path," changed");
            var folder=dir.CreateSubdirectory("staging"); File.WriteAllText(Path.Combine(folder.FullName,"child"),"child");
            Directory.Move(folder.FullName,Path.Combine(dir.FullName,"arrived"));
            var drains=Task.WhenAll(feed.DrainAsync("one",default),feed.DrainAsync("two",default));
            using var stop=new CancellationTokenSource(); var running=feed.RunAsync(stop.Token); await drains; stop.Cancel();
            try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            foreach(var id in new[]{"one","two"})
                Check.Require(store.Seen.TryGetValue(id,out var rows) && rows.GetValueOrDefault(name)==LocalStat.Read(path) && rows.GetValueOrDefault("alias")==LocalStat.Read(alias) && rows.GetValueOrDefault("arrived/child") is {Size:5},"A member missed a hard link or renamed folder's child");
        }
        finally { dir.Delete(true); }
    }
    private sealed class Recorder : IObservedStore, ILog
    {
        internal readonly Dictionary<long,IReadOnlyList<string>> Known=[];
        internal readonly Dictionary<string,Dictionary<string,LocalFacts?>> Seen=[];
        public void Line(string text) => Console.WriteLine(text);
        public Task<IReadOnlyList<string>> PathsByLocalIdAsync(string pairId,long fileId,CancellationToken ct) => Task.FromResult(Known.GetValueOrDefault(fileId) ?? (IReadOnlyList<string>)[]);
        public Task ApplyLocalAsync(string pairId,IReadOnlyList<LocalSeen> seen,JournalPosition? cursor,CancellationToken ct)
        {
            if(!Seen.TryGetValue(pairId,out var rows)) Seen[pairId]=rows=new(PathNames.Comparer);
            foreach(var row in seen) rows[row.Path]=row.Facts;
            return Task.CompletedTask;
        }
        public Task MarkLocalSubtreeAbsentAsync(string pairId,string key,CancellationToken ct) => Task.CompletedTask;
        public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<DueBatch> TakeDueAsync(string pairId, long nowMs, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task MakeDueAsync(string pairId, IReadOnlyList<string>? keys, CancellationToken ct) => throw new NotSupportedException();
        public Task ParkAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkRangeDirtyAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<long?> NextDueAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
    }
}
