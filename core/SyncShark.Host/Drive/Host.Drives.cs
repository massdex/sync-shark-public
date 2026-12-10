#if WINDOWS
using System.Collections.Concurrent;
using System.Diagnostics;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    internal sealed class Slot { internal readonly SemaphoreSlim Gate=new(1); internal Child? Child; internal string? Error; }
    internal sealed class Child(string account,DrivePreference preference,string directory) {
        internal readonly string Account=account, Directory=directory; internal readonly char Letter=preference.Letter; internal readonly string Title=preference.Title;
        internal Process? Process; internal Stream? Lifetime; internal bool Mounted, Draining;
        internal readonly TaskCompletionSource Registered=new(TaskCreationOptions.RunContinuationsAsynchronously), Ready=new(TaskCreationOptions.RunContinuationsAsynchronously), Exited=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly ConcurrentDictionary<string,Slot> drives=new(StringComparer.Ordinal);
    internal Slot DriveSlot(string account) => drives.GetOrAdd(account,_=>new());
    private readonly object children=new();
    private volatile bool endingDrives;
    private HostApi? driveApi;
    internal void AttachDrives(HostApi api) => driveApi=api;
    internal DriveStateRow DriveState(string account) {
        lock(children) {
            var slot=drives.GetValueOrDefault(account); bool mounted=slot?.Child is {Mounted:true,Draining:false};
            return new(account,DrivePreferences?.Drives?.GetValueOrDefault(account),mounted,slot?.Error,mounted ? true : null);
        }
    }
    private async Task SaveDrive(string account,DrivePreference? preference,CancellationToken ct) {
        await Gate.WaitAsync(ct);
        try { if(preference!=null || DrivePreferences?.Drives?.ContainsKey(account)==true) { IDrivePreferences settings=await OpenStore(ct); await settings.SetDriveAsync(account,preference,ct); } }
        finally { Gate.Release(); }
        Changed();
    }
    // Keep this account's mount gate through credential removal, so a simultaneous Enable cannot reattach it.
    internal async Task<string?> DisconnectDrive(string account,Func<Task<string?>> revoke,CancellationToken ct) {
        var slot=DriveSlot(account); await slot.Gate.WaitAsync(ct);
        try {
            await StopChild(slot); await SaveDrive(account,null,ct); return await revoke();
        } finally { slot.Gate.Release(); }
    }
    internal async Task<ApiResult> ConfigureDrive(string account,DrivePreference? preference,bool persist,CancellationToken ct) {
        var slot=DriveSlot(account); Child? launched=null;
        try {
            await slot.Gate.WaitAsync(ct);
            try {
                if(endingDrives && preference!=null) return new(ApiResult.NotReady);
                preference=preference?.Validate();
                if(preference!=null && driveApi?.Connected(account)!=true) return new(ApiResult.Absent);
                if(persist) await SaveDrive(account,preference,ct);
                slot.Error=null;
                if(slot.Child is {} live && !live.Draining && preference?.Letter==live.Letter) launched=live;
                else { await StopChild(slot); if(preference!=null) launched=LaunchChild(slot,account,preference); }
            } finally {slot.Gate.Release();}
            if(launched!=null) await launched.Ready.Task.WaitAsync(ct);
            return new(ApiResult.Ok,DriveState(account));
        } catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)) {
            lock(children) if(slot.Child==launched) slot.Error=e.GetBaseException().Message;
            return new(ApiResult.Failed,DriveState(account),e.GetBaseException().Message);
        }
    }
    private Child LaunchChild(Slot slot,string account,DrivePreference pref) {
        var child=new Child(account,pref,SyncShark.Core.Act.DriveImages.NewRun());
        try {
            lock(children) {
                if(drives.Values.Any(s=>s.Child?.Letter==pref.Letter)) throw new IOException(Text.Get(TextKey.DriveLetterUsed));
                slot.Child=child;
            }
            if(DriveInfo.GetDrives().Any(d=>char.ToUpperInvariant(d.Name[0])==pref.Letter)) throw new IOException(Text.Get(TextKey.DriveLetterUsed));
            var process=DriveProgram.Start(InstallerNames.DriveMount,driveApi!.instance,account,pref.Letter.ToString(),pref.Title,child.Directory);
            lock(children) child.Process=process;
            _=Reap(process); return child;
        } catch {lock(children) if(slot.Child==child)slot.Child=null;RemoveEmptyRun(child.Directory);throw;}
        finally {child.Registered.TrySetResult();}
        async Task Reap(Process process) {
            await process.WaitForExitAsync(); Stream? pipe;
            lock(children) {
                if(slot.Child!=child) return;
                pipe=child.Lifetime; child.Mounted=false; slot.Child=null;
                var reason=Text.Get(TextKey.DriveChildExited,(TextArg.Value,process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if(!child.Draining) slot.Error=reason;
                child.Ready.TrySetException(new IOException(reason));
            }
            try { pipe?.Dispose();process.Dispose(); RemoveEmptyRun(child.Directory); }
            finally {child.Exited.TrySetResult();Changed();}
        }
    }
    private static void RemoveEmptyRun(string directory) {
        try { Directory.Delete(directory); }
        catch(IOException) { /* Nonempty runs retain failed or unlabelled images. */ }
        catch(UnauthorizedAccessException e) {new DiagnosticLog().Line(e.Message);}
    }
    private async Task StopChild(Slot slot) {
        Child? child; Stream? pipe;
        lock(children) {child=slot.Child;if(child==null)return;child.Draining=true;child.Mounted=false;pipe=child.Lifetime;child.Ready.TrySetException(new IOException(Text.Get(TextKey.DriveUnconfirmed)));}
        pipe?.Dispose(); await child.Exited.Task;
    }
    private Task RestoreDrives(CancellationToken ct) => driveApi==null || DrivePreferences?.Drives is not {} saved ? Task.CompletedTask : Task.WhenAll(saved.Select(p=>Task.Run(()=>ConfigureDrive(p.Key,p.Value,false,ct),ct)));
    internal async Task EndDrives() { endingDrives=true; await Task.WhenAll(drives.Keys.Select(id=>Task.Run(()=>ConfigureDrive(id,null,false,default)))); }
}
#endif
