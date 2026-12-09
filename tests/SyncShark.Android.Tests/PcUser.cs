namespace SyncShark.Core.Tests.Convergence;

// TreeCompare.Local calls the platform fixture to distinguish a link from a directory it can enter.
internal static class PcUser
{
    internal static bool IsLink(string path, FileAttributes attributes) => attributes.HasFlag(FileAttributes.ReparsePoint);
}
