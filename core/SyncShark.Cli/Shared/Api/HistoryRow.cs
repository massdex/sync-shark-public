using SyncShark.Cli.Shared;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One activity row: a run line with the run it belongs to and its pair's display name.</summary>
public sealed record HistoryRow(RunLine Line, RunHistory? Run, string PairName);
