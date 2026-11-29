namespace SyncShark.Cli.Shared;

public readonly record struct RunEvent(RunEventKind Kind, string What, string Path, string Detail, string Outcome) { public static RunEvent Parse(string line) => throw new NotImplementedException(); }
