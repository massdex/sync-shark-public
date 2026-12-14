namespace SyncShark.Core.Contracts;

/// <summary>How a first run decides differing files.</summary>
public enum FirstRunPolicy { NewestWins, LocalWins, DropboxWins }
