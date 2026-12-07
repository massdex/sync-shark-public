using Microsoft.Win32;
using SyncShark.Core.Contracts;

namespace SyncShark.Host;

internal static class ExplorerIntegration
{
    private const string Key = @"Software\Massdex\SyncShark\ExplorerMenu";
    internal static void Publish(IReadOnlyList<PairDef> pairs)
    {
        var roots = pairs.Select(p => PathNames.NormalizeLocalPath(p.LocalRoot)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        using (var current = Registry.CurrentUser.OpenSubKey(Key))
            if (current?.GetValue("LocalRoots") is string[] existing && existing.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase)) return;
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        key?.SetValue("LocalRoots", roots, RegistryValueKind.MultiString);
    }
}
