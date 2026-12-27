#if WINDOWS
using System.Collections.Concurrent;
using System.Diagnostics;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;

namespace SyncShark.Host;

internal sealed partial class HostDrives(Host host)
{
    internal sealed class Slot {
        internal readonly SemaphoreSlim Gate=new(1);
        internal Child? Child;
        internal string? Error;
    }
    internal sealed class Child(string account,DrivePreference preference,string directory) {
        internal readonly string Account=account, Directory=directory;
        internal readonly char Letter=preference.Letter;
        internal readonly string Title=preference.Title;
        internal Process? Process;
        internal Stream? Lifetime;
        internal bool Mounted, Draining;
        internal readonly TaskCompletionSource Registered=new(TaskCreationOptions.RunContinuationsAsynchronously), Exited=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<string?> Ready=new(TaskCreationOptions.RunContinuationsAsynchronously); // Null, or why there is no drive.
    }
    private readonly ConcurrentDictionary<string,Slot> drives=new(StringComparer.Ordinal);
    internal Slot DriveSlot(string account) => drives.GetOrAdd(account,_=>new());
    private readonly SemaphoreSlim runtimeSetup=new(1); // All accounts share the Windows runtime.
    internal async Task EnsureDriveSupport(Func<string,CancellationToken,Task<int>> run,CancellationToken ct) {
        await runtimeSetup.WaitAsync(ct);
        try {
            if(!await DriveProgram.RuntimeReady(run,ct) && await run(InstallerNames.DriveInstall,ct)!=0)
                throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
        } finally {runtimeSetup.Release();}
    }
    private readonly object children=new();
    private readonly CancellationTokenSource ending=new(); // Set once: a stopping host starts no drive and gives up a set-up that Windows Installer does not have yet.
    private HostApi? driveApi;
    internal void AttachDrives(HostApi api) => driveApi=api;
    internal DriveStateRow DriveState(string account) {
        lock(children) {
            var slot=drives.GetValueOrDefault(account);
            bool mounted=slot?.Child is {Mounted:true,Draining:false};
            return new(account,host.DrivePreferences?.Drives?.GetValueOrDefault(account),mounted,slot?.Error,mounted ? true : null);
        }
    }
    private async Task<ApiResult> SaveDrive(string account,DrivePreference? preference,CancellationToken ct) {
        var saved=await host.Mutate(async ()=> {
            if(preference!=null || host.DrivePreferences?.Drives?.ContainsKey(account)==true) {
                IDrivePreferences settings=await host.OpenStore(ct);
                await settings.SetDriveAsync(account,preference,ct);
            }
            return new(ApiResult.Ok);
        },ct);
        if(!saved.IsOk()) return saved;
        host.Changes.Changed();
        ExplorerIntegration.DriveTitle(account,preference);
        return saved;
    }
    // Keep this account's mount gate through credential removal, so a simultaneous Enable cannot reattach it.
    internal async Task<string?> DisconnectDrive(string account,Func<Task<string?>> revoke,CancellationToken ct) {
        var slot=DriveSlot(account);
        await slot.Gate.WaitAsync(ct);
        try {
            await SaveDrive(account,null,ct);
            await StopChild(slot);
            return await revoke();
        } finally { slot.Gate.Release(); }
    }
    internal async Task<ApiResult> ConfigureDrive(string account,DrivePreference? preference,bool persist,CancellationToken ct) {
        if(Connections.IsGoogle(account)) return new(ApiResult.Absent);
        var slot=DriveSlot(account);
        Child? launched=null;
        try {
            await slot.Gate.WaitAsync(ct);
            try {
                if(ending.IsCancellationRequested && preference!=null) return new(ApiResult.NotReady);
                preference=preference?.Validate();
                if(preference!=null && driveApi?.Connected(account)!=true) return new(ApiResult.Absent);
                var setup = persist && preference!=null && slot.Child is not {Mounted:true,Draining:false};
                if(setup) {
                    lock(children) RequireFreeLetter(slot,preference!.Letter);
                }
                if(persist) {
                    var saved=await SaveDrive(account,preference,ct);
                    if(!saved.IsOk()) return saved;
                } else if(preference!=null) ExplorerIntegration.DriveTitle(account,preference);
                if(setup) {
                    using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,ending.Token);
                    await EnsureDriveSupport(DriveProgram.Run,stop.Token);
                }
                slot.Error=null;
                if(slot.Child is {} live && !live.Draining && preference?.Letter==live.Letter) launched=live;
                else {
                    await StopChild(slot);
                    if(preference!=null) launched=LaunchChild(slot,account,preference);
                }
            } finally {slot.Gate.Release();}
            if(launched!=null && await launched.Ready.Task.WaitAsync(ct) is {} stopped) throw new IOException(stopped);
            return new(ApiResult.Ok,DriveState(account));
        } catch(OperationCanceledException) when(ending.IsCancellationRequested && !ct.IsCancellationRequested) { return new(ApiResult.NotReady); }
        catch(ItemFailedException e) when(e.Cause is TextKey.SettingsSaveFailed or TextKey.RequestFailed) { throw; }
        catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)) {
            var reason=LogFiles.Report(nameof(ConfigureDrive),e.GetBaseException());
            lock(children) if(slot.Child==launched) slot.Error=reason;
            return new(ApiResult.Failed,DriveState(account),reason);
        }
    }
    // A letter is free when no other account's child claims it and the OS has no such drive; this account's own child is excluded because it is stopped or reused.
    private void RequireFreeLetter(Slot slot,char letter) {
        if(drives.Values.Any(s=>s!=slot && s.Child?.Letter==letter)) throw new IOException(Text.Get(TextKey.DriveLetterUsed));
        if(DriveInfo.GetDrives().Any(d=>char.ToUpperInvariant(d.Name[0])==letter)) throw new IOException(Text.Get(TextKey.DriveLetterUsed));
    }
    // One function: the drive program ends in the slot its launch claimed, so the launch and the wait for its end share that slot and child.
    private Child LaunchChild(Slot slot,string account,DrivePreference pref) {
        var child=new Child(account,pref,SyncShark.Core.Act.DriveImages.NewRun());
        try {
            lock(children) {
                RequireFreeLetter(slot,pref.Letter);
                slot.Child=child;
            }
            var process=DriveProgram.Start(InstallerNames.MountVerb,driveApi!.instance,account,pref.Letter.ToString(),pref.Title,child.Directory);
            lock(children) child.Process=process;
            LogFiles.Result(nameof(LaunchChild),ApiResult.Ok);
            _=Reap(process);
            return child;
        } catch (Exception error) {
            LogFiles.Result(nameof(LaunchChild),RunLog.FailureTag(error));
            lock(children) if(slot.Child==child)slot.Child=null;
            RemoveEmptyRun(child.Directory);
            throw;
        }
        finally {child.Registered.TrySetResult();}
        async Task Reap(Process process) {
            var failure=(await process.StandardError.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            Stream? pipe;
            lock(children) {
                if(slot.Child!=child) return;
                pipe=child.Lifetime;
                child.Mounted=false;
                slot.Child=null;
                var reason=failure.Length!=0 ? failure : Text.Get(TextKey.DriveChildExited,(TextArg.Value,process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if(!child.Draining) slot.Error=reason;
                child.Ready.TrySetResult(reason);
            }
            LogFiles.Result(nameof(Reap),process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try {
                pipe?.Dispose();
                process.Dispose();
                RemoveEmptyRun(child.Directory);
            }
            finally {
                child.Exited.TrySetResult();
                host.Changes.Changed();
            }
        }
    }
    private static void RemoveEmptyRun(string directory) {
        // Nonempty runs retain failed or unlabelled images.
        try {
            Directory.Delete(directory);
            LogFiles.Result(nameof(RemoveEmptyRun),ApiResult.Ok);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { LogFiles.Result(nameof(RemoveEmptyRun),RunLog.FailureTag(e)); }
    }
    private async Task StopChild(Slot slot) {
        Child? child;
        Stream? pipe;
        lock(children) {
            child=slot.Child;
            if(child==null)return;
            child.Draining=true;
            child.Mounted=false;
            pipe=child.Lifetime;
            child.Ready.TrySetResult(Text.Get(TextKey.DriveUnconfirmed));
        }
        pipe?.Dispose();
        await child.Exited.Task;
    }
    internal Task RestoreDrives(CancellationToken ct) => driveApi==null || host.DrivePreferences?.Drives is not {} saved ? Task.CompletedTask : Task.WhenAll(saved.Select(p=>Task.Run(async ()=>LogFiles.Result(nameof(RestoreDrives),(await ConfigureDrive(p.Key,p.Value,false,ct)).Status),ct)));
    internal async Task EndDrives() {
        await ending.CancelAsync();
        await Task.WhenAll(drives.Keys.Select(id=>Task.Run(()=>ConfigureDrive(id,null,false,default))));
    }
}
#endif
