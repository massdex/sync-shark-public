namespace SyncShark.Core.Contracts;

/// <summary>The local and remote facts saved at agreement, used as the baseline for later changes.</summary>
public sealed record BaseFacts(bool IsFolder, long? LocalFileId, long? LocalSize, long? LocalMtimeTicks, string? RemoteId, string? RemoteRev, string? RemoteHash, long? RemoteSize, long? RemoteModified,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Missed = false);
