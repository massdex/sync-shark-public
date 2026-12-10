namespace SyncShark.Cli.Shared.Api;
/// <summary>Splits one selection at the common pipe limit without changing its account, order or operands.</summary>
public interface IFileSelection
{
    int Count {get;}
    IFileSelection Slice(int start,int count);
    string PathAt(int index);
}
