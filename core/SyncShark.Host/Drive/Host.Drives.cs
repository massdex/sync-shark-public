#if WINDOWS
using System.Collections.Concurrent;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    private sealed class Slot { internal readonly SemaphoreSlim Gate=new(1); internal IDisposable? Mount; internal string? Error; }
    private readonly ConcurrentDictionary<string,Slot> drives=new(StringComparer.Ordinal);
    private volatile bool endingDrives;
    private HostApi? driveApi;
    internal void AttachDrives(HostApi api) => driveApi=api;
    internal DriveStateRow DriveState(string account) {
        var slot=drives.GetValueOrDefault(account);
        return new(account,DrivePreferences?.Drives?.GetValueOrDefault(account),slot?.Mount!=null,slot?.Error,WinFspRuntime.Ready());
    }
    private async Task SaveDrive(string account,DrivePreference? preference,CancellationToken ct) {
        await Gate.WaitAsync(ct);
        try { if(preference!=null || DrivePreferences?.Drives?.ContainsKey(account)==true) { IDrivePreferences settings=await OpenStore(ct); await settings.SetDriveAsync(account,preference,ct); } }
        finally { Gate.Release(); }
        Changed();
    }
    // Keep this account's mount gate through credential removal, so a simultaneous Enable cannot reattach it.
    internal async Task<string?> DisconnectDrive(string account,Func<Task<string?>> revoke,CancellationToken ct) {
        var slot=drives.GetOrAdd(account,_=>new()); await slot.Gate.WaitAsync(ct);
        try {
            var result=await ConfigureLocked(slot,account,null,true,ct);
            return result.IsOk() ? await revoke() : result.Reason ?? result.Status;
        } finally { slot.Gate.Release(); }
    }
    internal async Task<ApiResult> ConfigureDrive(string account,DrivePreference? preference,bool persist,CancellationToken ct) {
        var slot=drives.GetOrAdd(account,_=>new()); await slot.Gate.WaitAsync(ct);
        try { return await ConfigureLocked(slot,account,preference,persist,ct); } finally { slot.Gate.Release(); }
    }
    private async Task<ApiResult> ConfigureLocked(Slot slot,string account,DrivePreference? preference,bool persist,CancellationToken ct) {
        try {
            if(endingDrives && preference!=null) return new(ApiResult.NotReady);
            preference=preference?.Validate();
            if(persist && preference!=null && driveApi?.Connected(account)!=true) return new(ApiResult.Absent);
            var previous=DrivePreferences?.Drives?.GetValueOrDefault(account);
            if(persist) await SaveDrive(account,preference,ct);
            slot.Error=null;
            if(slot.Mount!=null && previous?.Letter==preference?.Letter && preference!=null) return new(ApiResult.Ok,DriveState(account));
            var old=slot.Mount; slot.Mount=null; old?.Dispose();
            if(preference!=null) {
                if(driveApi==null || !driveApi.Connected(account)) throw new IOException(Text.Get(TextKey.DriveAccountDisconnected));
                if(DriveInfo.GetDrives().Any(d=>char.ToUpperInvariant(d.Name[0])==preference.Letter)) throw new IOException(Text.Get(TextKey.DriveLetterUsed));
                if(!WinFspRuntime.Ready()) throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
                var ops=new DriveOperations(driveApi,account,(IDriveImages)LocalFiles,()=>topology.Select(p=>p.LocalRoot),KeepDriveSave);
                DrivePreference Current()=>DrivePreferences?.Drives?.GetValueOrDefault(account) ?? preference;
                slot.Mount=OpenInstalled(account,ops,Current,title=>SaveDrive(account,(Current() with {Title=title}).Validate(),default).GetAwaiter().GetResult());
            }
            return new(ApiResult.Ok,DriveState(account));
        } catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)) {
            slot.Error=e.GetBaseException().Message; return new(ApiResult.Failed,DriveState(account),slot.Error);
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static IDisposable OpenInstalled(string account,DriveOperations ops,Func<DrivePreference> preference,Action<string> title) => new DriveMount(account,ops,preference,title);
    private Task RestoreDrives(CancellationToken ct) => driveApi==null || DrivePreferences?.Drives is not {} saved ? Task.CompletedTask : Task.WhenAll(saved.Select(p=>Task.Run(()=>ConfigureDrive(p.Key,p.Value,false,ct),ct)));
    private async Task EndDrives() { endingDrives=true; await Task.WhenAll(drives.Keys.Select(id=>Task.Run(()=>ConfigureDrive(id,null,false,default)))); }
}
#endif
