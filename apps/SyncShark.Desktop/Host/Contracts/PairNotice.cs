namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>One open notice, read only.</summary>
public sealed record PairNotice(string Path, string Reason, string Fix);
