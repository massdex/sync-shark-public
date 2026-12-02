namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>A stored exclusion with its side, path and kind.</summary>
public sealed record StoredExclusion(string ExclusionId, ExclusionSide Side, string Path, ExclusionKind Kind);
