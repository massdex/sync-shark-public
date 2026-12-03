using Massdex.SyncShark.Desktop.Host;
namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;
public static class SyncAllCoordinator
{
    public static async Task<string> Repair(IStructuredHost host,string id,string name,Action<string>? progress=null) { try { return HostOutcomeText.ForPair(name,await host.Call("pair.repair",new RepairPair(id),progress:progress==null?null:text=>progress(HostOutcomeText.ForPair(name,text)))); } catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return HostOutcomeText.ForPair(name,e.Message); } }
    public static async Task<string> RepairEnabledPairs(IStructuredHost host) => string.Join(Environment.NewLine,await Task.WhenAll(host.Pairs.Where(p=>p.Definition.Enabled).Select(p=>Repair(host,p.Definition.Id,p.Definition.Name))));
}
