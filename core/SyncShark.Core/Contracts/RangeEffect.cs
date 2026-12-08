namespace SyncShark.Core.Contracts;

/// <summary>Which baseline rows of a range a Save clears: none, only rows not clean, or all.</summary>
public enum BaseClear { None, Unclean, All }

/// <summary>A Save's effect on the rows of one range: clear their baseline and or mark them due.</summary>
public sealed record RangeEffect(string Key, BaseClear Clear, bool MarkDue);
