namespace SyncShark.Core.Contracts;

/// <summary>Which baseline rows of a range a Save clears: none, only rows not clean, or all.</summary>
public enum BaseClear { None, Unclean, All }
