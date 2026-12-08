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
        if (stage.Length != size || !StringComparer.OrdinalIgnoreCase.Equals(digest, actual))
            throw new ItemFailedException(path, stage.Length != size ? TextKey.DownloadIncomplete : TextKey.DownloadHashMismatch, null);
        stage.Position = 0;
    }
}
