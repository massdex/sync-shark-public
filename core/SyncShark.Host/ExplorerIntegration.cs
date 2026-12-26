using Microsoft.Win32;
using SyncShark.Core.Contracts;

namespace SyncShark.Host;

internal static class ExplorerIntegration
{
    private static readonly (string Key, string RootsValue) Contract = ReadContract();
    private static (string, string) ReadContract()
    {
        using var contract = EmbeddedJson.Load(typeof(ExplorerIntegration).Assembly, "ExplorerMenu.contract.json");
        return (contract.RootElement.GetProperty("ProjectionKey").GetString()!, contract.RootElement.GetProperty("RootsValue").GetString()!);
    }

    // Without a preference the drive is switched off, and its name goes.
    internal static void DriveTitle(string account,DrivePreference? preference)
    {
        const string label="_LabelFromReg";
        // Explorer names a network drive from its UNC mount point, not its volume label.
        var point=@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\#"+DrivePreference.NetworkPrefix(account).Replace('\\','#');
        if(preference==null) {
            using var named=Registry.CurrentUser.OpenSubKey(point,true);
            named?.DeleteValue(label,false);
            return;
        }
        using var key=Registry.CurrentUser.CreateSubKey(point);
        key.SetValue(label,preference.Title,RegistryValueKind.String);
    }

    internal static void Publish(IReadOnlyList<PairDef> pairs)
    {
        var roots = pairs.Select(p => PathNames.NormalizeLocalPath(p.LocalRoot)).Distinct(PathNames.Comparer)
            .OrderBy(PathNames.Key, StringComparer.Ordinal).ToArray();
        using (var current = Registry.CurrentUser.OpenSubKey(Contract.Key))
            if (current?.GetValue(Contract.RootsValue) is string[] existing && existing.SequenceEqual(roots, PathNames.Comparer)) return;
        using var key = Registry.CurrentUser.CreateSubKey(Contract.Key);
        key?.SetValue(Contract.RootsValue, roots, RegistryValueKind.MultiString);
    }
}
