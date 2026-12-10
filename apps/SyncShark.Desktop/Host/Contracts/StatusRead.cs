namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Desktop status snapshot; setup activity is local, not part of the host protocol.</summary>
public readonly record struct StatusRead(ApiResult Reply, HostInfo? Host, IReadOnlyList<PairInfo> Pairs, bool IsUpdating = false)
{
    internal static StatusRead Installing => new(new(ApiResult.Unavailable), null, [], true);
}
