namespace SyncShark.Core.Contracts;

/// <summary>Operations that change an item's path, including a case-only rename.</summary>
public static class MoveOperation
{
    /// <summary>Whether the operation changes an item's path.</summary>
    public static bool IsMove(this Op op) => op is Op.MoveLocal or Op.MoveRemote or Op.RenameCaseLocal or Op.RenameCaseRemote or Op.RenameRemote;
    /// <summary>The same for an operation's stored name; false for any other text.</summary>
    public static bool IsMove(string name) => EnumNames.TryExact<Op>(name, out var op) && op.IsMove();
}
