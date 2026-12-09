namespace SyncShark.Core.Contracts;

public interface IContentHash : IDisposable
{
    void Append(ReadOnlySpan<byte> bytes);
    string Finish();
}
