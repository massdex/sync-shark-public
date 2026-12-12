namespace SyncShark.Core.Contracts;

/// <summary>The stored observations, last agreement and retry state for one pair-relative item.</summary>
public sealed record ItemRow(string Key, string Path, string? LocalName, string? RemoteName, LocalFacts? Local, RemoteFacts? Remote, BaseFacts? Base, int Tries, string? LastError);
