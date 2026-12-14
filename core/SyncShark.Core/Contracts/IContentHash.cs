namespace SyncShark.Core.Contracts;

/// <summary>Builds a provider-compatible digest incrementally from a file’s bytes in order.</summary>
public interface IContentHash : IDisposable
{
    /// <summary>Adds the next bytes to the digest.</summary>
    void Append(ReadOnlySpan<byte> bytes);
    /// <summary>Completes the digest and returns its text representation.</summary>
    string Finish();
}
