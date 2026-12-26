using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.Act;

/// <summary>Folder handles from the top down, held together and released together from the last one up.</summary>
internal sealed class HeldFolders : IDisposable
{
    private readonly Stack<SafeFileHandle> held = new();
    internal SafeFileHandle Last => held.Peek();
    internal void Add(SafeFileHandle folder) => held.Push(folder);
    public void Dispose() { while (held.TryPop(out var folder)) folder.Dispose(); }
}
