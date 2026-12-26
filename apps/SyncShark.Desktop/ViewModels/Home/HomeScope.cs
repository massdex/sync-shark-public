namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>What Home shows now: its picked pair (empty for all), the displayed pairs, the filters, the account and the serving host.</summary>
internal sealed record HomeScope(string? Selected, IReadOnlyList<PairInfo> Pairs, string Show, string Period, string Account, HostInfo? Peer, bool Usable);
