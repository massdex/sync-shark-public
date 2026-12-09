namespace SyncShark.Cli.Shared.Api;

public sealed record Wake(long Generation, long? Position, bool Available);
