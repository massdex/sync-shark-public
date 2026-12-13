namespace SyncShark.Core.Contracts;

public sealed record Step(Op Op, ItemRow Row, string? Target = null, string? Note = null, ItemRow? Other = null);
