namespace SyncShark.Core.Contracts;

/// <summary>Operations that change an item's path, including a case-only rename.</summary>
public static class MoveOperation
{
    public static bool IsMove(this Op op) => op is Op.MoveLocal or Op.MoveRemote or Op.RenameCaseLocal or Op.RenameCaseRemote or Op.RenameRemote;
    public static bool IsMove(string name) => EnumNames.TryExact<Op>(name, out var op) && op.IsMove();
}
