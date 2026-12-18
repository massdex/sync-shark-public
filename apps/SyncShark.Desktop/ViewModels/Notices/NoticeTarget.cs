namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>The owning pair and item returned by a current-notices query.</summary>
public sealed record NoticeTarget(string PairId, string PairName, ItemInfo Item, bool Hidden);
