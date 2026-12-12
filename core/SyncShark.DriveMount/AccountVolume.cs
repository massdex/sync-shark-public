#if WINDOWS
using System.Security.AccessControl;
using System.Security.Principal;
using Fsp;
using Fsp.Interop;
using Info = Fsp.Interop.FileInfo;

namespace SyncShark.DriveMount;

internal sealed partial class AccountVolume(DriveOperations ops, Func<DrivePreference> preference,Action<string> label) : FileSystemBase
{
    private readonly DriveDirectory directory = new(ops);
    private readonly Dictionary<string,DriveNode> names = new(PathNames.Comparer);
    private readonly Dictionary<string,DriveNode> ids = new(StringComparer.Ordinal);
    private volatile bool stopping;
    private readonly TaskCompletionSource stopped=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Stopped=>stopped.Task;
    public override void DispatcherStopped(bool normally) { if(!normally) stopped.TrySetResult(); }
    private readonly byte[] security = Descriptor();
    private static byte[] Descriptor()
    {
        using var me = WindowsIdentity.GetCurrent(); var sid = me.User ?? throw new UnauthorizedAccessException();
        var sd=new FileSecurity(); sd.SetOwner(sid); sd.SetGroup(sid); sd.SetAccessRuleProtection(true,false);
        sd.AddAccessRule(new(sid,FileSystemRights.FullControl,AccessControlType.Allow));
        return sd.GetSecurityDescriptorBinaryForm();
    }
    private static string Relative(string name) => name == "\\" ? "" : PathNames.NormalizeCommandPath(name);
    public override int ExceptionHandler(Exception ex) => ex switch {
        FileNotFoundException => STATUS_OBJECT_NAME_NOT_FOUND, DirectoryNotFoundException => STATUS_OBJECT_PATH_NOT_FOUND,
        UnauthorizedAccessException => STATUS_ACCESS_DENIED, NotSupportedException => STATUS_NOT_SUPPORTED,
        ArgumentException or OverflowException => STATUS_INVALID_PARAMETER, _ => STATUS_UNEXPECTED_IO_ERROR };

    private DriveNode Lookup(string path,bool browse=false)
    {
        lock(names) if (names.TryGetValue(path,out var held)) return held;
        return new(path,(browse ? directory.Lookup(path) : null) ?? ops.Stat(path));
    }
    private int Admit(DriveNode input,uint options,uint access,bool create,out object node,out object desc,out Info info,out string normalized)
    {
        node = desc = null!; info = default; normalized = null!;
        bool writer = !input.Facts.IsFolder && (create || (access & (uint)(FileSystemRights.WriteData|FileSystemRights.AppendData)) != 0);
        lock(names) {
            var n = (input.Published ? ids.GetValueOrDefault(input.Facts.Id) : null) ?? names.GetValueOrDefault(input.Path) ?? input;
            if (create && n != input) return STATUS_OBJECT_NAME_COLLISION;
            if (n.Detached || n.Deleted) return STATUS_OBJECT_NAME_NOT_FOUND;
            if (writer && n.Writer) return STATUS_SHARING_VIOLATION;
            if (writer) n.Writer = true;
            if(n.PathUnknown && n.Published && input.Facts.Id==n.Facts.Id) { n.Path=input.Path;n.PathUnknown=false; }
            n.Opens++; names[n.Path] = n; if(n.Published) ids[n.Facts.Id] = n;
            node = n; desc = new DriveHandle(writer);
            if((options & FILE_DELETE_ON_CLOSE)!=0 && !n.Facts.IsFolder) MarkDelete(n,(DriveHandle)desc,true);
            info = Describe(n); return STATUS_SUCCESS;
        }
    }
    public override int Open(string name,uint options,uint access,out object node,out object desc,out Info info,out string normalized) { using var op=Enter(); return Admit(Lookup(Relative(name),(options & FILE_DELETE_ON_CLOSE)==0 && (access & (uint)(FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles))==0),options,access,false,out node,out desc,out info,out normalized); }
    public override int Create(string name,uint options,uint access,uint attributes,byte[] descriptor,ulong allocation,out object node,out object desc,out Info info,out string normalized)
    {
        using var op=Enter();
        node = desc = null!; normalized = null!; info = default; var path = Relative(name);
        if (path.Length == 0) return STATUS_ACCESS_DENIED;
        try { Lookup(path); return STATUS_OBJECT_NAME_COLLISION; } catch(FileNotFoundException) { }
        if ((options & FILE_DIRECTORY_FILE) != 0) { ops.CreateFolder(path); return Open(name,options,access,out node,out desc,out info,out normalized); }
        var n = new DriveNode(path,new(path,"",null,false,0,0,null));
        try { n.Load(ops,true); n.Dirty = true;
            int status = Admit(n,options,access,true,out node,out desc,out info,out normalized);
            if (status != STATUS_SUCCESS) n.Release(); return status;
        } catch { n.Release(); throw; }
    }
    private static Info Describe(DriveNode n)
    {
        var f = n.Facts; var file = n.Dirty && n.Image != null ? new System.IO.FileInfo(n.Image) : null;
        ulong size=ulong.CreateSaturating(file?.Length ?? f.Size ?? 0); // FILE_INFO has no negative unknown length.
        return new() { FileAttributes=(uint)(f.IsFolder?FileAttributes.Directory:FileAttributes.Normal), FileSize=size, AllocationSize=size,
            LastWriteTime= file != null ? (ulong)file.LastWriteTimeUtc.ToFileTimeUtc() : f.Modified is not {} modified ? 0 : (ulong)DateTimeOffset.FromUnixTimeSeconds(modified).ToFileTime() };
    }
    public override int GetFileInfo(object node,object desc,out Info info) { using var op=Enter();lock(node) info = Describe((DriveNode)node); return STATUS_SUCCESS; }
    public override int GetSecurityByName(string name,out uint attributes,ref byte[] descriptor) {
        using var op=Enter();var n=Lookup(Relative(name),true); attributes=(uint)(n.Facts.IsFolder ? FileAttributes.Directory : FileAttributes.Normal); if(descriptor!=null) descriptor=security; return STATUS_SUCCESS; }
    public override int GetSecurity(object node,object desc,ref byte[] descriptor) { using var op=Enter();descriptor=security; return STATUS_SUCCESS; }
    public override int SetSecurity(object node,object desc,AccessControlSections sections,byte[] descriptor) { using var op=Enter();return descriptor.AsSpan().SequenceEqual(security) ? STATUS_SUCCESS : STATUS_NOT_SUPPORTED; }
    public override int GetVolumeInfo(out VolumeInfo info) { using var op=Enter();info=default; (info.TotalSize,info.FreeSize)=ops.Quota(); info.SetVolumeLabel(preference().Title); return STATUS_SUCCESS; }
    public override int SetVolumeLabel(string title,out VolumeInfo info) { using var op=Enter();label(title); return GetVolumeInfo(out info); }
    private void Forget(DriveNode n) {
        lock(names) { if (names.GetValueOrDefault(n.Path)==n) names.Remove(n.Path); if (ids.GetValueOrDefault(n.Facts.Id)==n) ids.Remove(n.Facts.Id); }
    }
    private DriveNode[] Snapshot() { lock(names) return names.Values.Concat(ids.Values).Distinct().ToArray(); }
    private void FinalSave(DriveNode n) {
        try { Save(n); }
        catch(Exception e) when(e is not OutOfMemoryException && n.Image!=null) { Detach(n,n.Path,e.Message); }
    }
    private void Detach(DriveNode n,string target,string reason) {
        n.Detached=true; Forget(n);
        try { ops.Keep(target,reason,n.Image!); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException) {Console.Error.WriteLine(e.Message);} // Preserve unlabelled bytes and settle other nodes.
    }
    public override void Cleanup(object node,object desc,string name,uint flags) {
        if(stopping)return; using var op=Enter();var n=(DriveNode)node; lock(n) {
            if ((flags & CleanupDelete)!=0 && !n.Detached && !n.Deleted) {
                try { if(n.Facts.IsFolder) throw new NotSupportedException(); var selected=n.DeleteSelection ?? n.Facts; if(selected.Id.Length!=0) ops.Delete(n.CurrentPath(ops),selected); n.Deleted=true; n.Dirty=false; Forget(n); }
                catch(Exception e) when(e is not OutOfMemoryException) { if(n.Dirty && n.Image!=null) Detach(n,n.Path,e.Message); else Console.Error.WriteLine(e.Message); }
            } else if (((DriveHandle)desc).Writable) FinalSave(n);
        }
    }
    public override void Close(object node,object desc) {
        if(stopping)return; using var op=Enter();var n=(DriveNode)node; var handle=(DriveHandle)desc; lock(n) { handle.Dispose(); lock(names) {
            if(handle.Writable) n.Writer=false; if(--n.Opens!=0) return; Forget(n); }
            if(n.Dirty && !n.Deleted && !n.Detached && n.Image!=null) Detach(n,n.Path,Text.Get(TextKey.DriveSaveUnconfirmed));
            n.Release(); }
    }
    private static void MarkDelete(DriveNode n,DriveHandle h,bool on) {
        if(h.DeleteRequested==on) return;
        h.DeleteRequested=on;
        if(on) { if(n.DeleteRequests++==0) n.DeleteSelection=n.Facts; }
        else if(--n.DeleteRequests==0) n.DeleteSelection=null;
    }
    public override int SetDelete(object node,object desc,string name,bool on) {
        using var op=Enter();var n=(DriveNode)node; lock(n) {
            if(on && CanDelete(node,desc,name)!=STATUS_SUCCESS) return STATUS_ACCESS_DENIED;
            MarkDelete(n,(DriveHandle)desc,on); return STATUS_SUCCESS;
        }
    }
    public override int CanDelete(object node,object desc,string name) {using var op=Enter();return ((DriveNode)node).Facts.IsFolder ? STATUS_ACCESS_DENIED : STATUS_SUCCESS;}
}
#endif
