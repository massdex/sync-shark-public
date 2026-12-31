using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for pair.add; FirstSync (who wins) and OneSide choose this pair's first sync only (app default when omitted).
/// Ignores are stored with the new pair, so its first run already honours them; an omitted or empty list adds nothing to the inherited rules.
/// Download agrees to download the online-only files that the change needs.</summary>
public sealed record AddPair([property: JsonRequired] string Name, [property: JsonRequired] string Local, [property: JsonRequired] string Remote, [property: JsonRequired] string Account, string? FirstSync = null, string? OneSide = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? Ignores = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FolderStateChange[]? Rows = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Download = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RemoteRootId = null);
