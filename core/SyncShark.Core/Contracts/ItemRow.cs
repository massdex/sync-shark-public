namespace SyncShark.Core.Contracts;

public sealed record ItemRow(string Key, string Path, string? LocalName, string? RemoteName, LocalFacts? Local, RemoteFacts? Remote, BaseFacts? Base, int Tries, string? LastError);
