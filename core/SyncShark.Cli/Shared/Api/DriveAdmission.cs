namespace SyncShark.Cli.Shared.Api;

/// <summary>The authenticated host's assignment to this live child, never a caller-supplied grant.</summary>
public sealed record DriveAdmission(string Instance,int Version,int Pid,string Account,char Letter,string RunDirectory);
