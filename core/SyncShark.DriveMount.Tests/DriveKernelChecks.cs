using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SyncShark.Cli.Shared.Api;
using SyncShark.DriveMount;
using SyncShark.Core.LocalFeed;

namespace SyncShark.DriveMount.Tests;

// An explicit, disposable Windows runner only. The ordinary check registry never mounts a volume.
internal static class DriveKernelChecks
{
    internal static async Task<int> Run(CancellationToken stop)
    {
        if(!WinFspRuntime.Ready()) {
            Console.Error.WriteLine("NOT RUN: supported WinFsp is not registered on this runner.");
            return 2;
        }
        using var f=new DriveFixture();
        var occupied=DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0])).ToHashSet();
        char free=Enumerable.Range('D','Z'-'D'+1).Select(c=>(char)c).First(c=>!occupied.Contains(c));
        var preference=new DrivePreference(free,"Drive checks");
        using var mount=new MountedVolume("fixture",f.Ops,()=>preference,title=>preference=preference with {Title=title});
        var root=$"{free}:\\";
        foreach(string mode in new[]{"close","duplicate","mapping","flush-error"}) {
            var key="DriveCheck"+Guid.NewGuid().ToString("N");
            using var ack=new EventWaitHandle(false,EventResetMode.ManualReset,key);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allow=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.BeforeUpload=async ()=>{
                entered.TrySetResult();
                await allow.Task;
            };
            f.Acknowledge=()=>ack.Set();
            f.UploadError=mode=="flush-error"?ApiResult.Unknown:null;
            var client=new ProcessStartInfo("dotnet") {UseShellExecute=false};
            client.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach(var arg in new[]{"--drive-kernel-client",mode,Path.Combine(root,mode),key}) client.ArgumentList.Add(arg);
            using var child=Process.Start(client)!;
            var exit=child.WaitForExitAsync(stop);
            try {
                if(await Task.WhenAny(entered.Task,exit)==exit) {
                    var earlyExit=await AwaitExit(child,exit);
                    throw new IOException($"{mode} completed before the uploader was reached (exit {earlyExit}).");
                }
            }
            finally {allow.TrySetResult();}
            var code=await AwaitExit(child,exit);
            Check.Require(code==0,$"Kernel {mode}: exit {code}");
            if(mode!="flush-error") Check.Require(f.Files[mode].Body is [7],"Close returned without committing the staged byte");
        }
        f.BeforeUpload=null;
        f.Acknowledge=null;
        f.UploadError=null;
        f.Files.Add("folder",("id:folder",null,null));
        using(var handle=LocalNative.CreateFileW(Path.Combine(root,"folder"),(uint)System.Security.AccessControl.FileSystemRights.Delete,
            (uint)(FileShare.ReadWrite|FileShare.Delete),IntPtr.Zero,(uint)FileMode.Open,LocalNative.BackupSemantics | (uint)FileOptions.DeleteOnClose,IntPtr.Zero)) {
            if(handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Check.Require(f.Files.ContainsKey("folder"),"Folder deleted before close");
        }
        var item=f.Calls.Single(c=>c.Method=="item.delete").Input.GetProperty("items").EnumerateArray().Single();
        Check.Require(item.GetProperty("id").GetString()=="id:folder" && !item.TryGetProperty("rev",out _) && !f.Files.ContainsKey("folder"),"Close did not delete the mounted folder by ID");
        f.Files.Add("full",("id:full",null,null));
        f.Files.Add("full/child",("id:child","1",[1]));
        var full=Path.Combine(root,"full");
        try {
            Directory.Delete(full);
            throw new InvalidDataException("RemoveDirectory removed a full folder");
        } catch(IOException) { }
        Check.Require(f.Files.ContainsKey("full/child"),"A refused folder delete removed its contents");
        Directory.Delete(full,true);
        Check.Require(!f.Files.Keys.Any(name=>name.StartsWith("full",StringComparison.Ordinal)),"Removing the contents first did not delete the folder");
        foreach(string mode in new[]{"replace","move-replace","move-replace-closed"}) {
            f.Files["destination"]=("d","old",[1]);
            f.Files["source"]=("s","temp",[9]);
            var client=new ProcessStartInfo("dotnet") {UseShellExecute=false};
            client.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach(var arg in new[]{"--drive-kernel-client",mode,root,"unused"})client.ArgumentList.Add(arg);
            using var child=Process.Start(client)!;
            var code=await AwaitExit(child,child.WaitForExitAsync(stop));
            Check.Require(code==0 && f.Files["destination"].Id=="d" && f.Files["destination"].Body is [9] && !f.Files.ContainsKey("source"),$"Kernel {mode} did not preserve the destination identity and replace its bytes.");
        }
        return 0;
    }
    private static async Task<int> AwaitExit(Process child,Task exit) {
        try { await exit; }
        finally { if(!child.HasExited) child.Kill(true); }
        return child.ExitCode;
    }
    [DllImport("kernel32.dll",EntryPoint="MoveFileExW",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool MoveReplacing(string from,string to,uint flags);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool DuplicateHandle(nint source,SafeFileHandle handle,nint target,out SafeFileHandle duplicate,uint access,bool inherit,uint options);
    internal static int Client(string mode,string path,string key)
    {
        if(mode is "replace" or "move-replace" or "move-replace-closed") {
            var to=Path.Combine(path,"destination");
            var from=Path.Combine(path,"source");
            using var captured=mode=="move-replace-closed" ? null : File.OpenHandle(to,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(mode=="replace") File.Replace(from,to,null); // ReplaceFileW
            else if(!MoveReplacing(from,to,1)) throw new System.ComponentModel.Win32Exception(); // MOVEFILE_REPLACE_EXISTING
            return 0;
        }
        using var ack=EventWaitHandle.OpenExisting(key);
        using var file=File.OpenHandle(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
        if(mode=="mapping") {
            RandomAccess.SetLength(file,1);
            using var map=MemoryMappedFile.CreateFromFile(file,null,1,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,true);
            using var view=map.CreateViewAccessor();
            file.Dispose();
            view.Write(0,(byte)7);
            view.Flush();
            view.Dispose();
            map.Dispose();
        // A mapped view can outlive an ordinary handle. Observe the final byte after the last mapping is released.
        } else {
            RandomAccess.Write(file,new byte[]{7},0);
            if(mode=="flush-error") {
                try {
                    RandomAccess.FlushToDisk(file);
                    return 1;
                }
                catch(IOException) {return 0;}
            }
            if(mode=="duplicate") {
                using var proc=Process.GetCurrentProcess();
                if(!DuplicateHandle(proc.Handle,file,proc.Handle,out var duplicate,0,false,2)) throw new System.ComponentModel.Win32Exception();
                using(duplicate) {
                    file.Dispose();
                    if(ack.WaitOne(0)) return 1;
                }
            } else file.Dispose();
        }
        return ack.WaitOne(0)?0:1;
    }
}
