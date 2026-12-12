namespace SyncShark.Core.Contracts;

/// <summary>What became of one rename: done, not sent because a check or the rules refused it, or the provider's reply.</summary>
public enum RenameOutcome { Done, Changed, Clash, Unusable, Refused, TooMany, Busy, Unconfirmed }
