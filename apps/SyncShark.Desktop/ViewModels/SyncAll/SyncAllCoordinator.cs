using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;
public static class SyncAllCoordinator
{
    public static async Task<string> Repair(IStructuredHost host,string id,string name,bool failuresOnly=false)
    {
        try {
            var reply = await host.Call(HostMethods.PairRepair,new RepairPair(id));
            if (failuresOnly && reply.IsOk()) return string.Empty;
            var text = HostOutcomeText.Display(reply);
            if (reply.IsOk() && HostOutcomeText.Data<RunEvent?>(reply)?.RepairDirtied() is {} count) text = DesktopText.Format("RepairDirtiedCount",count);
            return HostOutcomeText.ForPair(name,text);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return HostOutcomeText.ForPair(name,e.Message); }
    }
    /// <summary>Repairs each of the given pairs that is not paused: the caller passes the pairs its surface shows.</summary>
    public static async Task<string> RepairSyncingPairs(IStructuredHost host,IEnumerable<PairInfo> pairs,bool failuresOnly=false) {
        var replies=await Task.WhenAll(pairs.Where(p=>!p.Definition.Rules.Paused).Select(p=>Repair(host,p.Definition.Id,p.Definition.Name,failuresOnly)));
        return string.Join(Environment.NewLine,failuresOnly ? replies.Where(text=>text.Length!=0) : replies.DefaultIfEmpty(DesktopText.Get("NoSyncingPairs")));
    }
    /// <summary>Pauses or resumes one pair, or every pair when none is given; a pause carries its chosen duration's resume time.</summary>
    public static async Task<string> Pause(IStructuredHost host,PairInfo? pair,bool paused,object? duration=null,bool failuresOnly=false)
    {
        var reply = await host.Call(HostMethods.PairSetPaused,new SetPaused(paused,pair?.Definition.Id,paused ? PauseChoice.ResumeAt(duration) : null));
        if (failuresOnly && reply.IsOk()) return string.Empty;
        return pair == null ? HostOutcomeText.Display(reply) : HostOutcomeText.ForPair(pair.Definition.Name,reply);
    }
}
