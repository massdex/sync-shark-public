namespace SyncShark.Cli.Shared.Api;

/// <summary>Reply to pair.setExclusion: one outcome per requested row and the pair's rules after the call.</summary>
public sealed record FolderStates(IReadOnlyList<FolderStateOutcome> Rows, SyncShark.Core.Contracts.PairRules Rules,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string,string[]>? Siblings = null);
