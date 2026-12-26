namespace SyncShark.Core.Contracts;

/// <summary>One Dropbox observation: a path and its facts, or null facts when nothing is there.</summary>
public sealed record RemoteSeen(string Path, RemoteFacts? Facts);
