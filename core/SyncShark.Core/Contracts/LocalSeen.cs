namespace SyncShark.Core.Contracts;

public sealed record LocalSeen(string Path, LocalFacts? Facts, bool NeedsMark = false);
