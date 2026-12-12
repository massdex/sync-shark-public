namespace SyncShark.Core.Contracts;
/// <summary>A retained local version which has not been saved to the account.</summary>
public sealed record FailedSaveRow(string Account,string Path,string Reason,string LocalPath);
