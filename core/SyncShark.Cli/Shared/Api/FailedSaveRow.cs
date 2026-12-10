namespace SyncShark.Cli.Shared.Api;
public sealed record FailedSaveRow(string Account,string Path,string Reason,string LocalPath);
