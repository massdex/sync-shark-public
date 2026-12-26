namespace SyncShark.Core.Contracts;

/// <summary>What became of one write: done, not done because the item changed or is gone, worth trying again, unknown because the reply was lost, or refused for good.</summary>
public enum Outcome { Done, Changed, Transient, Lost, Permanent }
