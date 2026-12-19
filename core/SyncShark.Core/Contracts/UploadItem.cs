namespace SyncShark.Core.Contracts;

/// <summary>Describes the content and destination of one upload.</summary>
public sealed record UploadItem(Stream Content, string RemotePath, string? IfRev, LocalFacts Source,
    string? LocalRelativePath = null, string? RemoteRelativePath = null, PairActivitySlot.WorkingFile? File = null);
