namespace SyncShark.Core.Contracts;

/// <summary>A Save's effect on the rows of one range: clear their baseline and or mark them due.</summary>
public sealed record RangeEffect(string Key, BaseClear Clear, bool MarkDue);
