using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Connects the default service or names one client file or retained account.</summary>
public sealed record ConnectAccount(
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Service = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ClientFile = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Account = null);
