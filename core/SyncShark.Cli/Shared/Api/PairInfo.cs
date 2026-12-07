namespace SyncShark.Cli.Shared.Api;

public sealed record PairInfo(PairDef Definition, bool Running, string? Phase, long? Notices, DateTimeOffset? LastSuccessfulFullEnd, RepairSpan? RunningFull = null, RepairSpan? LastEndedFull = null,bool HistoryReadable = false, string? ProblemText = null, string? CurrentLog = null);
