using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The visible state of a running pair, without its stored definition or history.</summary>
public sealed record PairLiveStatus(string Phase, bool ObservationAttached, PairActivityInfo? Activity);
