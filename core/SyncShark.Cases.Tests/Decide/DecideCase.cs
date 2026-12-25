using SyncShark.Core.Decide;

namespace SyncShark.Cases.Tests.Decide;

/// <summary>One decision example: the facts of an item and the step they must lead to.</summary>
public sealed record DecideCase(string Id, DecideInput Input, Op Op, TextKey? Note = null, string? Target = null)
{
    /// <summary>The whole step the engine must answer with.</summary>
    public Step Expected => new(Op, Input.Row, Target, Note?.ToString());
}
