namespace SyncShark.Core.Contracts;

public sealed record WriteResult(Outcome Outcome, RemoteFacts? Facts, string? Error, TimeSpan? Wait)
{
    public static readonly WriteResult Cancelled = new(Outcome.Transient, null, nameof(OperationCanceledException), null);
}
