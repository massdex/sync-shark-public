namespace SyncShark.Core.Contracts;

/// <summary>Content hashing shared by uploads, downloads and the bin: one pass over the bytes, verified against Dropbox's facts.</summary>
public static class ContentDigest
{
    /// <summary>Hashes the input to its end, copying each buffer to <paramref name="copy"/> when given.</summary>
    public static async Task<string> Digest(Stream input, IContentHash hash, Stream? copy, CancellationToken ct, Action? progress = null)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(EngineSettings.StreamCopyBufferBytes);
        try
        {
            int n;
            while ((n = await input.ReadAsync(buffer.AsMemory(), ct)) != 0)
            {
                hash.Append(buffer.AsSpan(0, n));
                if (copy != null)
                {
                    await copy.WriteAsync(buffer.AsMemory(0, n), ct);
                    progress?.Invoke();
                }
            }
            return hash.Finish();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>Copies a download body into its stage and fails unless the stage holds exactly the expected size and content hash.</summary>
    public static async Task VerifyBody(string path, long size, string digest, Stream body, IContentHash hash, FileStream stage, CancellationToken ct, Action? progress = null)
    {
        var actual = await Digest(body, hash, stage, ct, progress);
        stage.Flush(true);
        Check(path,size,digest,stage.Length,actual);
        stage.Position = 0;
    }

    /// <summary>Verify already staged bytes while holding the file against substitution through its consumer's completion.</summary>
    public static async Task VerifyBody(string path,long size,string digest,FileStream held,IContentHash hash,CancellationToken ct)
    {
        Check(path,size,digest,held.Length,await Digest(held,hash,null,ct));
    }

    private static void Check(string path,long size,string digest,long length,string actual)
    {
        if (length != size || !StringComparer.OrdinalIgnoreCase.Equals(digest, actual))
            throw new ItemFailedException(path, length != size ? TextKey.DownloadIncomplete : TextKey.DownloadHashMismatch, null);
    }
}
