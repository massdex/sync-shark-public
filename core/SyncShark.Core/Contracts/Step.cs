namespace SyncShark.Core.Contracts;

/// <summary>One decided action for one item, with its target, its notice, for a move the row of the new name, and what a comparison with the record found changed.</summary>
public sealed record Step(Op Op, ItemRow Row, string? Target = null, string? Note = null, ItemRow? Other = null, TextKey? Reason = null);
