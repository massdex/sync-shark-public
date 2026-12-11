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
