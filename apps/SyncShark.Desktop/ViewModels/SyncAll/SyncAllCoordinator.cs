using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.SyncAll;

/// <summary>
/// Repair each enabled pair in the released list and report its own outcome.
/// </summary>
public static class SyncAllCoordinator
{
    /// <summary>Collects terminal Repair results for the enabled pairs in the released list.</summary>
    public static string RepairEnabledPairs(IStructuredHost host)
    {
        var list = host.Execute("pairs list");
        if (!list.Succeeded) return HostOutcomeText.Display(list);
        return string.Join(Environment.NewLine, host.Pairs.Where(p => p.Enabled).Select(p => p.Name + Environment.NewLine + HostOutcomeText.Display(host.ForPair("repair", p.Id))));
    }
}
