namespace Massdex.SyncShark.Engine;

/// <summary>How the one store composition opens the published image: the writer, the writer that may create it on first add, or a query's own read-only connection (Snapshot: every read at one committed state), which the query owns and disposes.</summary>
public enum StoreAccess { Writer, FirstAdd, Read, Snapshot }
