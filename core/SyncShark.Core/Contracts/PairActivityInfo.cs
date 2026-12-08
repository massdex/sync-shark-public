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
    long? FileSize = null);
