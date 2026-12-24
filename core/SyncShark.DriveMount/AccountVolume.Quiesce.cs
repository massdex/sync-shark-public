namespace SyncShark.DriveMount;

internal sealed partial class AccountVolume
{
    private readonly ReaderWriterLockSlim callbacks=new(LockRecursionPolicy.SupportsRecursion);
    private readonly CancellationTokenSource listings=new();
    private readonly struct Operation(ReaderWriterLockSlim gate) : IDisposable {public void Dispose()=>gate.ExitReadLock();}
    private Operation Enter() {
        bool recursive=callbacks.IsReadLockHeld;
        callbacks.EnterReadLock();
        if(!recursive && stopping) {
            callbacks.ExitReadLock();
            throw new IOException(Text.Get(TextKey.DriveUnconfirmed));
        }
        return new(callbacks);
    }
    internal void Stop() {
        stopping=true;
        listings.Cancel();
        directory.Invalidate();
        callbacks.EnterWriteLock();
        callbacks.ExitWriteLock(); // All pre-cutoff callbacks have returned; later ones cannot touch a node.
        foreach(var n in Snapshot()) lock(n) {
            if(n.Dirty && n.DeleteRequests!=0 && !n.Detached && n.Image!=null) Detach(n,n.Path,Text.Get(TextKey.DriveSaveUnconfirmed));
            else FinalSave(n);
        }
    }
    internal void ReleaseClean() {foreach(var n in Snapshot()) lock(n) {if(!n.Dirty && !n.Detached) n.Release();}}
}
