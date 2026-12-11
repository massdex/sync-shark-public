namespace SyncShark.Cli.Shared.Api;
/// <summary>Splits one selection at the common pipe limit without changing its account, order or operands.</summary>
public interface IFileSelection
{
    /// <summary>Number of selected paths.</summary>
    int Count {get;}
    /// <summary>Selects a contiguous range for one request.</summary>
    IFileSelection Slice(int start,int count);
    /// <summary>Returns the path at the requested selection index.</summary>
    string PathAt(int index);
}

// Requests with an Items array share the pipe window; the concrete record keeps its other operands.
internal interface IFileSelection<T> : IFileSelection
{
    T[] Items { get; }
    IFileSelection WithItems(T[] items);
    int IFileSelection.Count => Items.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => WithItems(Items[start..(start+count)]);
}
