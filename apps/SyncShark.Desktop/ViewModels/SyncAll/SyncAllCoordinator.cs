using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;
public static class SyncAllCoordinator
{
    public static async Task<string> Repair(IStructuredHost host,string id,string name)
    {
        try {
            var reply = await host.Call("pair.repair",new RepairPair(id));
            var text = HostOutcomeText.Display(reply);
            if (reply.IsOk() && HostOutcomeText.Data<RunEvent?>(reply) is {} end) {
                var dirtied = end.Detail.Split(';',StringSplitOptions.TrimEntries).FirstOrDefault(field=>field.StartsWith("dirtied=",StringComparison.Ordinal));
                if (dirtied != null && int.TryParse(dirtied.AsSpan("dirtied=".Length),out var count)) text = DesktopText.Format("RepairMarkedCount",count);
            }
            return HostOutcomeText.ForPair(name,text);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return HostOutcomeText.ForPair(name,e.Message); }
    }
    public static async Task<string> RepairSyncingPairs(IStructuredHost host) => string.Join(Environment.NewLine,(await Task.WhenAll(host.Pairs.Where(p=>!p.Definition.Rules.Paused).Select(p=>Repair(host,p.Definition.Id,p.Definition.Name)))).DefaultIfEmpty(DesktopText.Get("NoSyncingPairs")));
}
