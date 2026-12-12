namespace SyncShark.Cli.Shared.Api;

// Requests with an Items array share the pipe window; the concrete record keeps its other operands.
internal interface IFileSelection<T> : IFileSelection
{
    T[] Items { get; }
    IFileSelection WithItems(T[] items);
    int IFileSelection.Count => Items.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => WithItems(Items[start..(start+count)]);
}
