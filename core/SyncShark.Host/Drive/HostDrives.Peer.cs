#if WINDOWS
using System.Diagnostics;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;
internal sealed partial class HostDrives
{
    internal async Task<Child?> MatchDrive(Process peer) {
        while(true) {
            Task[] pending;
            lock(children) {
                foreach(var slot in drives.Values) if(slot.Child is {Process:{} p} child && !p.HasExited && !peer.HasExited && p.Id==peer.Id) return child;
                pending=drives.Values.Select(s=>s.Child).OfType<Child>().Where(c=>c.Process==null).Select(c=>c.Registered.Task).ToArray();
            }
            if(pending.Length==0)return null;
            await Task.WhenAll(pending);
        }
    }
    internal bool Live(Child c) {lock(children) return drives.GetValueOrDefault(c.Account)?.Child==c && c.Process is {HasExited:false};}
    internal DriveAdmission? Admit(Child c,Stream pipe,string instance) {
        lock(children) {
            if(!Live(c) || c.Draining && c.Lifetime==null) return null;
            c.Lifetime??=pipe;
            return new(instance,ApiWire.Version,c.Process!.Id,c.Account,c.Letter,c.Directory);
        }
    }
    internal ApiResult ChildList(Child c,Stream pipe) {
        lock(children) {
            if(!Live(c)) {
                if(c.Lifetime==pipe) Cli.Shared.LogFiles.Result(nameof(ChildList),ApiResult.Refused);
                return new(ApiResult.Refused);
            }
            if(c.Lifetime==pipe) {
                if(c.Draining || c.Mounted) {
                    Cli.Shared.LogFiles.Result(nameof(ChildList),ApiResult.Refused);
                    return new(ApiResult.Refused);
                }
                Cli.Shared.LogFiles.Result(nameof(ChildList),ApiResult.Ok);
                c.Mounted=true;
                c.Ready.TrySetResult(null);
                host.Changes.Changed();
            }
            var state=DriveState(c.Account);
            return new(ApiResult.Ok,new[]{state with { Preference=new DrivePreference(c.Letter,state.Preference?.Title ?? c.Title) }});
        }
    }
    internal async Task<ApiResult> ChildTitle(Child c,DriveSet set,CancellationToken ct) {
        if(set.Account!=c.Account || set.Preference?.Validate() is not {} pref || pref.Letter!=c.Letter) return new(ApiResult.Refused);
        // A draining child must not queue behind the account gate its shutdown is waiting on.
        var slot=drives[c.Account];
        if(!slot.Gate.Wait(TimeSpan.Zero,ct))return new(ApiResult.Refused);
        try {
            if(!Live(c) || c.Draining || !c.Mounted) return new(ApiResult.Refused);
            return await SaveDrive(c.Account,pref,ct);
        }
        finally { slot.Gate.Release(); }
    }
}
#endif
