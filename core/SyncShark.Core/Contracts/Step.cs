namespace SyncShark.Core.Contracts;

/// <summary>One decided action for one item, with its target, its notice and, for a move, the row of the new name.</summary>
public sealed record Step(Op Op, ItemRow Row, string? Target = null, string? Note = null, ItemRow? Other = null);
