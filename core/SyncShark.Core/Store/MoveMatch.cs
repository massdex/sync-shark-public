namespace SyncShark.Core.Store;

/// <summary>An item seen under a new path on one side, matched to its old row by identity. Waits: the old name's next try is still to come.</summary>
public sealed record MoveMatch(ItemRow From, ItemRow To, Side MovedOn, bool Waits = false);
