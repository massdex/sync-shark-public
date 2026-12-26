namespace SyncShark.Core.Contracts;

/// <summary>The reply to one Dropbox write: its outcome, the item's new facts, the error and the wait Dropbox asked for, each when given.</summary>
public sealed record WriteResult(Outcome Outcome, RemoteFacts? Facts, string? Error, TimeSpan? Wait)
{
    /// <summary>The reply for a write the caller cancelled.</summary>
    public static readonly WriteResult Cancelled = new(Outcome.Transient, null, nameof(OperationCanceledException), null);

    /// <summary>Whether Dropbox refused the request behind this failure. The text of a refusal names its route, status and reason: it is logged here, in a kind of line that Activity does not show, and the caller says the rest in our words.</summary>
    public static bool LogRefusal(ILog log, string operation, string path, Exception? error)
    {
        if (error is not RefusedReadException { StatusCode: not null, Reply: var reply }) return false;
        log.Line(LogLine.Of(LogLine.StageKind, operation, path, "", reply.Outcome.ToString(), error));
        return true;
    }
}
