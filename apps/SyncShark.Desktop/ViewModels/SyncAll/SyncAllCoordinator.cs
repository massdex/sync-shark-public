using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;
public static class SyncAllCoordinator
{
    internal static AsyncRelayCommand PairAction(IStructuredHost host, Func<object?,PairInfo?> displayed, Action<string> show,
        Func<Task<bool>>? resolveDraft = null, Func<bool>? available = null, Func<bool>? canStart = null, bool failuresOnly = false)
    {
        return new(async value => {
            if (displayed(value) is not {} pair) return;
            var p = pair.Definition;
            if (pair.CanCancelRepair) {
                var reply = await host.Call(HostMethods.PairCancelRepair,new PairId(p.Id));
                show(reply.IsOk() ? failuresOnly ? string.Empty : HostOutcomeText.ForPair(p.Name,ClientText.Get(ClientKey.RunOutcomeStopped)) : HostOutcomeText.ForPair(p.Name,reply));
            } else if (resolveDraft == null || await resolveDraft()) show(await Repair(host,p.Id,p.Name,failuresOnly));
        }, value => host.UnavailableReason == null && available?.Invoke() != false && displayed(value) is {} pair &&
            (pair.CanCancelRepair || PairStateMapper.CanStartRepair(pair) && canStart?.Invoke() != false), ex => show(ex.Message), restarts:true);
    }
    /// <summary>Reports one requested pair repair and credits its successful reply to a containing set.</summary>
    public static async Task<string> Repair(IStructuredHost host,string id,string name,bool failuresOnly=false, Action? completed=null)
    {
        try {
            var reply = await host.Call(HostMethods.PairRepair,new RepairPair(id));
            if (reply.IsOk()) completed?.Invoke();
            if (failuresOnly && reply.IsOk()) return string.Empty;
            var text = reply.Status == ApiResult.Cancelled ? ClientText.Get(ClientKey.RunOutcomeStopped) : HostOutcomeText.Display(reply);
            if (reply.IsOk() && HostOutcomeText.Data<RunEvent?>(reply)?.RepairDirtied() is {} count) text = DesktopText.Format("RepairDirtiedCount",count);
            return HostOutcomeText.ForPair(name,text);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return HostOutcomeText.ForPair(name,e.Message); }
    }
    /// <summary>Repairs each of the given pairs that is not paused: the caller passes the pairs its surface shows.</summary>
    public static async Task<string> RepairSyncingPairs(IStructuredHost host,IEnumerable<PairInfo> pairs,bool failuresOnly=false) {
        int done=0; LogFiles.Start(nameof(ClientKey.SyncAllNow));
        var replies=await Task.WhenAll(pairs.Where(p=>!p.Definition.Rules.Paused).Select(p=>Repair(host,p.Definition.Id,p.Definition.Name,failuresOnly,()=>Interlocked.Increment(ref done))));
        LogFiles.Summary(nameof(ClientKey.SyncAllNow),done,replies.Length-done);
        return string.Join(Environment.NewLine,failuresOnly ? replies.Where(text=>text.Length!=0) : replies.DefaultIfEmpty(DesktopText.Get("NoSyncingPairs")));
    }
    /// <summary>Pauses or resumes one pair, or every pair when none is given; a pause carries its chosen duration's resume time.</summary>
    public static async Task<string> Pause(IStructuredHost host,PairInfo? pair,bool paused,object? duration=null,bool failuresOnly=false)
    {
        ApiResult reply;
        do { reply = await host.Call(HostMethods.PairSetPaused,new SetPaused(paused,pair?.Definition.Id,paused ? PauseChoice.ResumeAt(duration) : null)); }
        while (HostOutcomeText.TryAgain(reply, new Services.WpfDialogService()) && (pair == null ||
            host.Pairs.Any(p => p.Definition.Id == pair.Definition.Id && p.Definition.Rules.Paused != paused)));
        if (failuresOnly && reply.IsOk()) return string.Empty;
        return pair == null ? HostOutcomeText.Display(reply) : HostOutcomeText.ForPair(pair.Definition.Name,reply);
    }
}
