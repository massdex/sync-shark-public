using Microsoft.Win32;
using SyncShark.Core.Contracts;

namespace SyncShark.Host;

internal static class ExplorerIntegration
{
    private static readonly (string Key, string RootsValue) Contract = ReadContract();
    private static (string, string) ReadContract()
    {
        using var contract = CliCatalogResource.Load(typeof(ExplorerIntegration).Assembly, "ExplorerMenu.contract.json");
        return (contract.RootElement.GetProperty("ProjectionKey").GetString()!, contract.RootElement.GetProperty("RootsValue").GetString()!);
    }

    internal static void DriveTitle(string account,DrivePreference preference)
    {
        // Explorer names a network drive from its UNC mount point, not its volume label.
        var point="#"+DrivePreference.NetworkPrefix(account).Replace('\\','#');
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\"+point);
        key.SetValue("_LabelFromReg",preference.Title,RegistryValueKind.String);
    }

    internal static void Publish(IReadOnlyList<PairDef> pairs)
    {
        var roots = pairs.Select(p => PathNames.NormalizeLocalPath(p.LocalRoot)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        using (var current = Registry.CurrentUser.OpenSubKey(Contract.Key))
            if (current?.GetValue(Contract.RootsValue) is string[] existing && existing.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase)) return;
        using var key = Registry.CurrentUser.CreateSubKey(Contract.Key);
        key?.SetValue(Contract.RootsValue, roots, RegistryValueKind.MultiString);
    }
}
