namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>What the flyout's Activity list shows now: the chosen filters as a host request, the shown pairs and the visible rows.</summary>
internal sealed record TrayFeedInput(ActivityRequest Selection, IReadOnlyCollection<PairInfo> Pairs, (int First,int Count) Viewport);
