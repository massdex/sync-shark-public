#if WINDOWS
namespace SyncShark.Host;

/// <summary>WinFsp may ask again for the entry that did not fit in its last buffer.</summary>
internal sealed class DriveHandle(bool writable) : IDisposable
{
    internal bool Writable => writable;
    internal bool DeleteRequested;
    private IAsyncEnumerator<RemoteSeen>? entries;
    private RemoteSeen? current;
    private string? previous;
    internal RemoteSeen? Next(string? marker,bool first,Func<IAsyncEnumerable<RemoteSeen>> list)
    {
        if (first) {
            if (marker != null && previous != null && PathNames.Same(marker,previous)) return current;
            if (marker == null || current == null || !PathNames.Same(marker,PathNames.Name(current.Path))) {
                Dispose(); entries=list().GetAsyncEnumerator();
                if(marker!=null) while(Advance() is {} item && !PathNames.Same(marker,PathNames.Name(item.Path))) { }
            }
        }
        return Advance();
    }
    private RemoteSeen? Advance() {
        previous = current == null ? null : PathNames.Name(current.Path);
        return current = entries!.MoveNextAsync().AsTask().GetAwaiter().GetResult() ? entries.Current : null;
    }
    public void Dispose() { entries?.DisposeAsync().AsTask().GetAwaiter().GetResult(); entries=null; previous=null; current=null; }
}
#endif
