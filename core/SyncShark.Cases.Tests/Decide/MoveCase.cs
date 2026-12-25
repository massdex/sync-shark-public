namespace SyncShark.Cases.Tests.Decide;

/// <summary>One example of a matched move: both rows, the side it was made on, and the move to mirror or the note when it is not mirrored.</summary>
public sealed record MoveCase(string Id, ItemRow From, ItemRow To, Side MovedOn, bool MovedTwice, Step? Move, string? Note);
