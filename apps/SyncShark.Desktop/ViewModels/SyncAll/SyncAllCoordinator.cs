using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;
/// <summary>Repairs all the pairs a screen shows and words the outcome.</summary>
public static class SyncAllCoordinator
{
    /// <summary>Repairs each of the given pairs that is not paused: the caller passes the pairs its surface shows.</summary>
    public static async Task<string> RepairSyncingPairs(IStructuredHost host,IEnumerable<PairInfo> pairs,bool failuresOnly=false) {
        int done=0; LogFiles.Start(nameof(ClientKey.SyncAllNow));
        var replies=await Task.WhenAll(pairs.Where(p=>!p.Definition.Rules.Paused).Select(p=>PairActions.Repair(host,p.Definition.Id,p.Definition.Name,failuresOnly,()=>Interlocked.Increment(ref done))));
        LogFiles.Summary(nameof(ClientKey.SyncAllNow),done,replies.Length-done);
        return string.Join(Environment.NewLine,failuresOnly ? replies.Where(text=>text.Length!=0) : replies.DefaultIfEmpty(ClientText.Get(ClientKey.NoSyncingPairs)));
    }
}
