using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Reports a pair’s definition and available status facts.</summary>
public sealed record PairInfo(PairDef Definition, bool Running, string? Phase, long? Notices, DateTimeOffset? LastSuccessfulFullEnd,
    RepairSpan? RunningFull = null, RepairSpan? LastEndedFull = null, bool HistoryReadable = false, string? ProblemText = null,
    string? CurrentLog = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncShark.Core.Contracts.PairActivityInfo? Activity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HoldReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ObservationAttached = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanCancelRepair = false);
