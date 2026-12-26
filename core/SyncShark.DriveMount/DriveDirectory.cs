using System.Runtime.CompilerServices;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.DriveMount;

/// <summary>Streams the active folder on first use and reuses its rows while its change cursor is current.</summary>
internal sealed class DriveDirectory
{
    private readonly DriveOperations ops;
    private readonly object gate=new();
    // One host output page across the mount; suspended readers keep an index, never a page of cached rows.
    private readonly OrderedDictionary<string,ItemMetadata> rows=new(PathNames.Comparer);
    private long generation;
    private Action<string,string?>? listing; // The listings under way from Dropbox: each hears of every change and knows whether it is its own.
    private ItemMetadata? folder;
    private CancellationTokenSource? watch;
    internal DriveDirectory(DriveOperations ops) {
        this.ops=ops;
        ops.Changed+=item=>Invalidate(PathNames.Parent(item),item);
    }
    // The list of parent changed; item is what changed in it, where that is known.
    private void Invalidate(string parent,string? item) {
        lock(gate) {
            listing?.Invoke(parent,item);
            if(folder!=null && Concerns(folder.Path,parent,item)) Reset();
        }
    }
    // A folder's list holds its own children, and ends with the folder when that or one above it goes elsewhere.
    private static bool Concerns(string listed,string parent,string? item) =>
        PathNames.Same(listed,parent) || item!=null && PathNames.IsSelfOrUnderKey(PathNames.Key(listed),PathNames.Key(item));
    internal void Reset() {
        lock(gate) {
            generation++;
            rows.Clear();
            folder=null;
            var stop=watch;
            watch=null;
            stop?.Cancel();
        }
    }
    internal ItemMetadata? Lookup(string path) {
        lock(gate) {
            if(folder==null) return null;
            if(PathNames.Same(path,folder.Path)) return folder;
            if(!PathNames.Same(PathNames.Parent(path),folder.Path)) return null;
            if(rows.TryGetValue(path,out var row)) return row;
            if(watch!=null) throw new FileNotFoundException(null,path);
            return null;
        }
    }
    // One listing: the kept rows and a new read answer under one gate and one generation, so a change between them cannot mix two states of the folder.
    internal async IAsyncEnumerable<ItemMetadata> Read(string path,ItemMetadata facts,DriveHandle handle,[EnumeratorCancellation] CancellationToken ct) {
        long view;
        bool warm,outdated=false;
        void Note(string parent,string? item) => outdated|=Concerns(path,parent,item);
        lock(gate) {
            warm=watch!=null && folder?.Id==facts.Id && PathNames.Same(folder.Path,path);
            if(!warm) {
                Reset();
                folder=facts with {Path=path};
                listing+=Note;
            }
            view=generation;
            handle.ListingCurrent=()=> {
                lock(gate) return warm ? view==generation : !outdated;
            };
        }
        if(warm) {
            for(int i=0;;i++) {
                ItemMetadata row;
                lock(gate) {
                    if(view!=generation || i==rows.Count) yield break;
                    row=rows.GetAt(i).Value;
                }
                yield return row;
            }
        }
        string? cursor=null;
        bool multiplePages=false;
        try {
            await foreach(var (entry,pageStart) in ops.Children(path,value=>cursor=value,ct)) {
                var child=PathNames.Child(path,entry.Name);
                var row=new ItemMetadata(child,entry.Id ?? throw new InvalidDataException(),entry.Rev,entry.IsFolder,entry.Size,entry.Modified,null);
                lock(gate) if(view==generation) {
                    if(pageStart && rows.Count!=0) {
                        rows.Clear();
                        multiplePages=true;
                    }
                    rows.Add(child,row);
                }
                yield return row;
            }
            lock(gate) if(view==generation && !multiplePages && !ct.IsCancellationRequested && !string.IsNullOrEmpty(cursor)) {
                watch=new();
                _ = Watch(view,cursor,watch);
            }
        } finally {
            lock(gate) {
                listing-=Note;
                if(view==generation && watch==null) Reset();
            }
        }
    }
    private async Task Watch(long view,string cursor,CancellationTokenSource stop) {
        try { await ops.WaitForChange(cursor,stop.Token).ConfigureAwait(false); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        catch(Exception e) when(e is not OutOfMemoryException) { Cli.Shared.LogFiles.App.Result(nameof(Watch),e.GetType().Name,error:e); }
        finally {
            lock(gate) {
                if(view==generation) {
                    watch=null;
                    Invalidate(folder!.Path,null);
                }
                stop.Dispose();
            }
        }
    }
}
