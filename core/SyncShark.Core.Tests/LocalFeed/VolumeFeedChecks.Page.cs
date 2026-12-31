using System.Collections;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Tests.LocalFeed;

// What happens on the PC while the reader places the records of one page.
internal static partial class VolumeFeedChecks
{
    // The reader looks an item up by its number and then asks for the item's stored names: that is the moment between two lookups.
    private sealed class StoredNames(ILookup<long,string> names,Dictionary<long,Action> after) : ILookup<long,string>
    {
        public IEnumerable<string> this[long id]
        {
            get
            {
                if(after.Remove(id,out var happens)) happens();
                return names[id];
            }
        }
        public int Count => names.Count;
        public bool Contains(long id) => names.Contains(id);
        public IEnumerator<IGrouping<long,string>> GetEnumerator() => names.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static readonly JournalPosition PageStart=new(7,128);

    // A pair with this many synced files, and the page that reports the close of each one, as Windows does without the names.
    private static (PairDef Pair,Recorder Store,ReplayJournal Journal,long[] Ids) ClosedPage(string root,int files)
    {
        var pair=LocalWalkChecks.Pair(root);
        var store=new Recorder();
        var parent=LocalWalk.Expected(pair.Roots!).FileId;
        var ids=Enumerable.Range(0,files).Select(i=>
        {
            var name="file"+i;
            var path=Path.Combine(root,name);
            File.WriteAllText(path,name);
            var id=LocalStat.Read(path)!.FileId;
            store.Known[id]=[name];
            return id;
        }).ToArray();
        var head=PageStart with {NextUsn=PageStart.NextUsn+(ulong)files};
        var records=ids.Select((id,i)=>Record(id,parent,PageStart with {NextUsn=PageStart.NextUsn+(ulong)i},0x80000000,null)).ToArray(); // USN_REASON_CLOSE
        return (pair,store,new(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,records)),ids);
    }

    // Reads the page and returns what stopped the pair. A reader that ends by itself was cancelled on the way.
    private static async Task<List<string>> ReadPage(PairDef pair,Recorder store,ReplayJournal journal,CancellationTokenSource stop)
    {
        List<string> stops=[];
        await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
        await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),PageStart,()=>{},(cause,_)=>
        {
            stops.Add(cause);
            stop.Cancel();
        },default);
        var running=feed.RunAsync(stop.Token);
        await Task.WhenAny(running,journal.NextRead.Task).WaitAsync(Check.HangLimit);
        stop.Cancel();
        await running;
        return stops;
    }

    // The user can move the pair folder between two lookups. Then nothing of the page is stored and the position stays; no way out keeps the folder open.
    private static async Task PairFolderLeavesDuringPage()
    {
        foreach(var (what,cause) in new (string,string?)[]{("moved",nameof(TextKey.LocalRootMissing)),("replaced",nameof(TextKey.FailRootChanged)),("cancelled",null)})
        {
            using var pc=new Convergence.PcUser();
            using var stop=new CancellationTokenSource();
            var root=Directory.CreateDirectory(pc.At("home/pair")).FullName;
            var (pair,store,journal,ids)=ClosedPage(root,3);
            store.AfterLookup[ids[0]]=()=>
            {
                if(cause==null)
                {
                    stop.Cancel();
                    return;
                }
                Directory.Move(root,pc.At("home/away"));
                if(what!="replaced") return;
                Directory.CreateDirectory(root);
                foreach(var file in Directory.EnumerateFiles(pc.At("home/away"))) File.Copy(file,Path.Combine(root,Path.GetFileName(file)));
            };
            var stops=await ReadPage(pair,store,journal,stop);
            Check.Require(stops.SequenceEqual(cause==null ? [] : [cause]) && store.Saves.Single().Position==PageStart && store.Seen[pair.Id].Count==0,
                $"Pair folder {what} during a page: stopped by [{string.Join(", ",stops)}], saved {string.Join(", ",store.Saves.Select(s=>s.Position?.NextUsn))}, stored {store.Seen[pair.Id].Count} rows");
            // Windows refuses to rename a folder while something below it is open.
            Directory.Move(pc.At("home"),pc.At("home after"));
        }
    }

}
