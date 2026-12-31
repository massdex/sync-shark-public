namespace SyncShark.Core.Contracts;

/// <summary>Describes the content and destination of one upload. A local file is given as a reader that opens it when its bytes are read. Together marks a file whose content may travel with those of others.</summary>
public sealed record UploadItem(Stream Content, string RemotePath, string? IfRev, LocalFacts Source,
    string? LocalRelativePath = null, string? RemoteRelativePath = null, PairActivitySlot.WorkingFile? File = null,
    bool Together = false);
