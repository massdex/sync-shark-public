namespace SyncShark.Core.LocalFeed;

/// <summary>A failed change-journal query or page read; its message names the page status and the native error.</summary>
public sealed class JournalSourceException(string message) : IOException(message);
