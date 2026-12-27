using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Resolves typed Desktop requests to wire method names in the host catalog.</summary>
internal static class HostMethods
{
    private static readonly (Dictionary<string,string> Methods,HashSet<string> Changing) Loaded=Load();
    private static Dictionary<string,string> Catalog => Loaded.Methods;
    /// <summary>The method names the catalog marks as state changes.</summary>
    internal static IReadOnlySet<string> Changing => Loaded.Changing;
    internal static string For<T>() => Named(typeof(T).Name);
    internal static string Named(string key) => Catalog[key];
    // Operations whose request type is not their catalog key are named by the key itself.
    internal static string HostGet {get;}=Catalog[nameof(HostGet)];
    internal static string HostWatch {get;}=Catalog[nameof(HostWatch)];
    internal static string HostSetSettings {get;}=Catalog[nameof(HostSetSettings)];
    internal static string FailedSaves {get;}=Catalog[nameof(FailedSaves)];
    internal static string DriveList {get;}=Catalog[nameof(DriveList)];
    internal static string PairGet {get;}=Catalog[nameof(PairGet)];
    internal static string PairList {get;}=Catalog[nameof(PairList)];
    internal static string AccountConnect {get;}=Catalog[nameof(AccountConnect)];
    internal static string AccountDisconnect {get;}=Catalog[nameof(AccountDisconnect)];
    internal static string ItemPin {get;}=Catalog[nameof(ItemPin)];
    internal static string ItemSetIgnored {get;}=Catalog[nameof(ItemSetIgnored)];
    internal static string ItemRetry {get;}=Catalog[nameof(ItemRetry)];
    internal static string ItemDeleteRefusedVersion {get;}=Catalog[nameof(ItemDeleteRefusedVersion)];
    internal static string ItemChooseDevice {get;}=Catalog[nameof(ItemChooseDevice)];
    internal static string ItemChooseDropbox {get;}=Catalog[nameof(ItemChooseDropbox)];
    internal static string ItemUseThisVersion {get;}=Catalog[nameof(ItemUseThisVersion)];
    internal static string PairAdd {get;}=Catalog[nameof(PairAdd)];
    internal static string PairRemove {get;}=Catalog[nameof(PairRemove)];
    internal static string PairCancelRepair {get;}=Catalog[nameof(PairCancelRepair)];
    internal static string PairRepair {get;}=Catalog[nameof(PairRepair)];
    internal static string PairAcceptRoots {get;}=Catalog[nameof(PairAcceptRoots)];
    internal static string PairSetPaused {get;}=Catalog[nameof(PairSetPaused)];
    internal static string PairSetExclusion {get;}=Catalog[nameof(PairSetExclusion)];
    internal static IReadOnlyList<string> Required {get;}=[For<FolderChildren>(),For<ItemSearch>(),For<ItemThumbnails>(),For<FolderChanges>(),For<AccountList>()];
    private static (Dictionary<string,string>,HashSet<string>) Load() {
        using var doc=EmbeddedJson.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
        return (CliCatalogResource.Methods(doc.RootElement),CliCatalogResource.ChangingMethods(doc.RootElement));
    }
}
