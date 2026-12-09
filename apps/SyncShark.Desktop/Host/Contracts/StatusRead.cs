namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Desktop status snapshot; setup activity is local, not part of the host protocol.
/// SettingsRefused is the host's non-OK answer when this read sent it the saved app settings.</summary>
public readonly record struct StatusRead(ApiResult Reply, HostInfo? Host, IReadOnlyList<PairInfo> Pairs, bool IsUpdating = false, ApiResult? SettingsRefused = null)
{
    internal static StatusRead Installing => new(new(ApiResult.Unavailable), null, [], true);
}
