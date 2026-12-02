namespace SyncShark.Core.Contracts;

public sealed record UploadItem(Stream Content, string RemotePath, string? IfRev, LocalFacts Source);
