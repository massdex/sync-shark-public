using Microsoft.Win32;
using SyncShark.Core.Contracts;

namespace SyncShark.Host;

internal static class ExplorerIntegration
{
    private static readonly string Key = ReadProjectionKey();
    private static string ReadProjectionKey()
    {
        using var contract = CliCatalogResource.Load(typeof(ExplorerIntegration).Assembly, "ExplorerMenu.contract.json");
        return contract.RootElement.GetProperty("ProjectionKey").GetString()!;
    }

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
