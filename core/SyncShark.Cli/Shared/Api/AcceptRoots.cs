using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for AcceptRoots; Differs and OneSide choose the first sync when Choice is first-sync (app default when omitted).
/// Account with Remote, its Dropbox folder, moves a pair and starts it afresh. Download agrees to download the online-only files that the change needs.</summary>
public sealed record AcceptRoots([property: JsonRequired] string Id, [property: JsonRequired] string Choice,
    string? Differs = null, string? OneSide = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Account = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Remote = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Local = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FolderStateChange[]? Rows = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] SyncShark.Core.Contracts.RootIds? ExpectedRoots = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Download = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RemoteRootId = null)
{
    // Keep, or with first-sync choices start afresh, the pair whose roots the user saw.
    internal static AcceptRoots For(SyncShark.Core.Contracts.PairDef pair, string? differs, string? oneSide) =>
        new(pair.Id, differs == null ? OptionKeys.KeepValue : OptionKeys.FirstSyncValue, differs, oneSide, ExpectedRoots: pair.Roots, RemoteRootId: pair.RemoteRootId);
    internal bool ValidChoice() => Choice is OptionKeys.KeepValue or OptionKeys.FirstSyncValue && (Account == null) == (Remote == null) &&
        (Account == null && Local == null || Choice == OptionKeys.FirstSyncValue);
}
