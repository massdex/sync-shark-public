using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels;
/// <summary>Sends the actions several screens offer for one pair, its Repair and its pause, and words their outcomes.</summary>
public static class PairActions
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
            // An open menu keeps the pair it was opened for, so the host's list says whether it is paused now.
            (pair.CanCancelRepair || !host.Pairs.Any(p => p.Definition.Id == pair.Definition.Id && p.Definition.Rules.Paused) && PairStateMapper.CanStartRepair(pair) && canStart?.Invoke() != false), ex => show(LogFiles.Report(nameof(PairActions),ex)), restarts:true);
    }
    /// <summary>Reports one requested pair repair and credits its successful reply to a containing set.</summary>
    public static async Task<string> Repair(IStructuredHost host,string id,string name,bool failuresOnly=false, Action? completed=null)
    {
        try {
            var reply = await host.Call(HostMethods.PairRepair,new RepairPair(id));
            if (reply.IsOk()) completed?.Invoke();
            if (failuresOnly && reply.IsOk()) return string.Empty;
            var text = reply.Status == ApiResult.Cancelled ? ClientText.Get(ClientKey.RunOutcomeStopped) : HostOutcomeText.Display(reply);
            if (reply.IsOk() && ApiExchange.Optional<RunEvent?>(reply)?.RepairDirtied() is {} count) text = ClientText.Format(ClientKey.RepairDirtiedCount,count);
            return HostOutcomeText.ForPair(name,text);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return HostOutcomeText.ForPair(name,LogFiles.Report(nameof(PairActions),e)); }
    }
    /// <summary>Pauses or resumes one pair, or every pair when none is given; a pause carries its chosen duration's resume time.</summary>
    public static async Task<string> Pause(IStructuredHost host,PairInfo? pair,bool paused,Services.IDialogService dialogs,object? duration=null,bool failuresOnly=false)
    {
        ApiResult reply; var target = host.BindCommand();
        do { reply = await target.Call(HostMethods.PairSetPaused,new SetPaused(paused,pair?.Definition.Id,paused ? PauseChoice.ResumeAt(duration) : null)); }
        while (HostOutcomeText.TryAgain(reply, dialogs) && (pair == null ||
            target.Pairs.Any(p => p.Definition.Id == pair.Definition.Id && p.Definition.Rules.Paused != paused)));
        if (failuresOnly && reply.IsOk()) return string.Empty;
        return pair == null ? HostOutcomeText.Display(reply) : HostOutcomeText.ForPair(pair.Definition.Name,reply);
    }
}
