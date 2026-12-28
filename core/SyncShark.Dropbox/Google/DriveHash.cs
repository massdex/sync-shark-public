using System.Security.Cryptography;

namespace SyncShark.Google;

// Drive hashes the bytes directly, not the sequence of block digests.
internal sealed class DriveHash : IContentHash
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    public void Append(ReadOnlySpan<byte> bytes) => hash.AppendData(bytes);
    public string Finish()
    {
        using (hash) return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    public void Dispose() => hash.Dispose();
}
