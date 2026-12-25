using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount;

/// <summary>WinFsp may ask again for the entry that did not fit in its last buffer.</summary>
internal sealed class DriveHandle(bool writable) : IDisposable
{
    internal bool Writable => writable;
    internal bool DeleteRequested;
    private IAsyncEnumerator<ItemMetadata>? entries;
    private ItemMetadata? current;
    private string? previous, beforePrevious;
    internal Func<bool>? ListingCurrent;
    internal ItemMetadata? Next(string? marker,bool first,Func<IAsyncEnumerable<ItemMetadata>> list,Func<string,bool> exists)
    {
        // WinFsp supplies the resume marker for a new buffer, not for each row within it.
        var last=first ? null : current;
        var requested=marker;
        var predecessor=first && PathNames.Same(marker,previous) ? beforePrevious : previous;
        bool restarted=false;
        while(true) {
            if(ListingCurrent?.Invoke()==false) {
                Dispose();
                marker=last==null ? requested : PathNames.Name(last.Path);
                first=restarted=true;
                // A vanished marker cannot be found by scanning the refreshed listing.
                if(marker!=null && !exists(marker)) marker=predecessor!=null && exists(predecessor) ? predecessor : null;
            }
            var row=NextEntry(marker,first,list);
            if((row==null && restarted) || ListingCurrent?.Invoke()!=false) {
                if(restarted && row!=null) {
                    beforePrevious=predecessor;
                    previous=last==null ? requested : PathNames.Name(last.Path);
                }
                return row;
            }
        }
    }
    private ItemMetadata? NextEntry(string? marker,bool first,Func<IAsyncEnumerable<ItemMetadata>> list) {
        if (first) {
            if (marker != null && previous != null && PathNames.Same(marker,previous)) return current;
            if (marker == null || current == null || !PathNames.Same(marker,PathNames.Name(current.Path))) {
                Dispose();
                entries=list().GetAsyncEnumerator();
                if(marker!=null) while(Advance() is {} item && !PathNames.Same(marker,PathNames.Name(item.Path))) { }
            }
        }
        return Advance();
    }
    private ItemMetadata? Advance() {
        beforePrevious=previous;
        previous = current == null ? null : PathNames.Name(current.Path);
        return current = entries!.MoveNextAsync().AsTask().GetAwaiter().GetResult() ? entries.Current : null;
    }
    public void Dispose() {
        entries?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        entries=null;
        beforePrevious=previous=null;
        current=null;
        ListingCurrent=null;
    }
}
