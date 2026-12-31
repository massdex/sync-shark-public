using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.Act;

/// <summary>Sets the sync ticks and pins that Explorer shows, never the content of a file.</summary>
internal static class ExplorerMarks
{
    internal static LocalFacts Badge(PairDef pair,System.Collections.Concurrent.ConcurrentQueue<(string Path,Exception Error)> unticked,
        Op op,string path,LocalFacts local,RemoteFacts? remote,BaseFacts? clear=null)
    {
        try
        {
            using var t=new HeldTarget(pair,path);
            bool pointer=LocalFacts.IsPointer(local); // Opening one to read data downloads it.
            using var read=t.Open(pointer ? LocalNative.ReadAttributes|LocalNative.ChangePermissions : LocalNative.ReadAttributes,FileShare.Read);
            var info=LocalNative.Info(read);
            bool linked=LocalNative.IsReparsePoint(info.Attributes);
            // Only an agreement record adopts a resident file observed with foreign pin intent masked.
            if(info.Links!=1 || (op!=Op.Record && linked!=LocalNative.IsReparsePoint(local.Cloud))) return local;
            bool synced=false, ownedFolder=false;
            var previous=linked ? CloudFiles.CfGetPlaceholderInfo(read,out synced,out ownedFolder).Version : null;
            if(linked && local.IsFolder && !ownedFolder) return local;
            FileVersion? version=clear!=null ? ("",clear.RemoteHash!,clear.RemoteSize.GetValueOrDefault()) : local.IsFolder ? null : Actor.Version(remote,path);
            // A move gives a file a new revision in Dropbox while an online-only file keeps its label: there, and to take a sign away, hash and size decide.
            if((pointer || clear!=null) && previous is {} label && version is {} recorded) version=recorded with { Rev=label.Rev };
            bool agreed=previous==version;
            if((synced && agreed)==(clear==null)) return local; // The sign to set stands already, or there is none to take away.
            if(pointer)
            {
                if(agreed && LocalNative.Facts(read,info)==local) CloudFiles.CfSetInSyncState(read,clear==null);
                return local;
            }
            using var h=LocalWrites.Hold(t.Full,LocalNative.MarkAccess,local);
            if(clear!=null) CloudFiles.CfSetInSyncState(h,false);
            else if(!linked) CloudFiles.CfConvertToPlaceholder(h,version,dehydrate:false);
            else CloudFiles.CfUpdatePlaceholder(h,version);
            return LocalNative.Facts(h);
        }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)) { unticked.Enqueue((path,e)); return local; } // Explorer status cannot fail a sync effect.
    }
    // Waiting items carry their own pending state; the root's mark covers only the root itself.
    internal static void MarkAgreedRoot(PairDef pair,ILog log)
    {
        try
        {
            using var h=NativeWrites.Open(pair.LocalRoot,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite);
            if(LocalNative.Info(h).Identity!=LocalWalk.Expected(pair.Roots!)) throw new ChangedUnderneathException(pair.LocalRoot);
            CloudFiles.CfGetPlaceholderInfo(h,out var synced);
            if(!synced) CloudFiles.CfSetInSyncState(h,true);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        { log.Line(LogLine.Of(LogLine.EffectKind,nameof(MarkAgreedRoot),pair.LocalRoot,"",nameof(RecordKind.Failed),e)); }
    }

    // Explorer status is best effort; only change the listed object, never its content or sync state.
    internal static void ReconcilePin(PairDef pair,string path,long id,bool excluded,ILog log)
    {
        try { SetPin(pair,path,id,excluded ? PinState.Excluded : PinState.Unspecified); }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException))
        { log.Line(LogLine.Of(LogLine.EffectKind,nameof(ReconcilePin),path,"",nameof(RecordKind.Failed),e)); }
    }

    /// <summary>Mark the relative file or folder with the requested pin intent.</summary>
    internal static void Pin(PairDef pair,PathScope scope,string path,bool pinned) =>
        SetPin(pair,PathNames.Composed(path),null,pinned ? PinState.Pinned : PinState.Unpinned,scope);

    private static void SetPin(PairDef pair,string path,long? id,PinState state,PathScope? scope=null)
    {
        using var t=new HeldTarget(pair,path);
        const uint access=LocalNative.WriteAttributes|LocalNative.ReadAttributes;
        using var h=id==null ? t.Open(access,FileShare.ReadWrite) : NativeWrites.Open(t.Full,access,FileShare.ReadWrite);
        var info=LocalNative.Info(h);
        var facts=LocalNative.Facts(h,info);
        if(facts.Size<0 || id!=null && (facts.FileId!=id || info.Links!=1) || LocalNative.IsReparsePoint(info.Attributes)!=LocalNative.IsReparsePoint(facts.Cloud))
            throw new ChangedUnderneathException(path);
        bool excluded=info.Attributes.HasFlag(LocalFacts.Excluded);
        if(scope!=null && (excluded || scope.Excludes(path,null,info.Folder))) return;
        if(scope==null && excluded==(state==PinState.Excluded)) return;
        CloudFiles.CfSetPinState(h,state);
    }
}
