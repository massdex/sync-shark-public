namespace SyncShark.Cli.Shared.Api;

public sealed record Wake(long Generation, long? Position, bool Available) {
    /// <summary>The last generation that invalidated full status; absent from older hosts.</summary>
    public long? LastStatusChange { get; init; }
}
