namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for AcceptRoots; Differs and OneSide choose the first sync when Choice is first-sync (app default when omitted).
/// Account with Remote, its Dropbox folder, moves a pair and starts it afresh.</summary>
public sealed record AcceptRoots([property: System.Text.Json.Serialization.JsonRequired] string Id, [property: System.Text.Json.Serialization.JsonRequired] string Choice,
    string? Differs = null, string? OneSide = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Account = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Remote = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Local = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FolderStateChange[]? Rows = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SyncShark.Core.Contracts.RootIds? ExpectedRoots = null)
{
    internal bool ValidChoice() => Choice is OptionKeys.KeepValue or OptionKeys.FirstSyncValue && (Account == null) == (Remote == null) &&
        (Account == null && Local == null || Choice == OptionKeys.FirstSyncValue);
}
