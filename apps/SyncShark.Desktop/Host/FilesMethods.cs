using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>The Files rail gate and its callers resolve the same typed requests against the host catalog.</summary>
internal static class FilesMethods
{
    private static readonly Dictionary<string,string> Catalog=Load();
    internal static string For<T>() => Catalog[typeof(T).Name];
    internal static IReadOnlyList<string> Required {get;}=[For<FolderChildren>(),For<ItemSearch>(),For<ItemThumbnails>(),For<FolderChanges>(),For<AccountList>()];
    private static Dictionary<string,string> Load() {
        using var doc=CliCatalogResource.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
        return CliCatalogResource.Methods(doc.RootElement);
    }
}
