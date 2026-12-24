namespace SyncShark.Core.Contracts;

/// <summary>One local observation: the path as stored on the device, and its facts, or null when nothing is there. NeedsMark: Explorer does not show it as synced yet.</summary>
public sealed record LocalSeen(string Path, LocalFacts? Facts, bool NeedsMark = false);
