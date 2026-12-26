namespace SyncShark.Core.Contracts;

/// <summary>Describes the current activity of one pair without retaining its history.</summary>
public sealed record PairActivityInfo(
    PairActivityKind Kind,
    Side? ReadSide = null,
    Side? WriteSide = null,
    string? ReadPath = null,
    string? WritePath = null,
    long? ItemCount = null,
    int? ItemIndex = null,
    long? BytesDone = null,
    long? BytesTotal = null,
    DateTimeOffset? RetryAtUtc = null,
    long? PlannedChanges = null,
    long? ProcessedChanges = null,
    int? DropboxPage = null,
    string? RepairFolder = null,
    string? WaitReason = null,
    long? FileSize = null)
{
    /// <summary>The producer's known cause, not a deduction from the path or the plan.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
    /// <summary>The affected item's type, when known for a move, a deletion or the retry of one file.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsFolder { get; init; }
}
