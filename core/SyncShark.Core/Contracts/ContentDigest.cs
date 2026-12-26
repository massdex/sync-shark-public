namespace SyncShark.Core.Contracts;

/// <summary>Content hashing shared by uploads, downloads and the bin: one pass over the bytes, verified against Dropbox's facts.</summary>
public static class ContentDigest
{
    private static readonly int CopyBufferBytes = SettingsParser.Load().StreamCopyBufferBytes;

    /// <summary>Hashes the input to its end, copying each buffer to <paramref name="copy"/> when given.</summary>
    public static async Task<string> Digest(Stream input, IContentHash hash, Stream? copy, CancellationToken ct, Action? progress = null)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(CopyBufferBytes);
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

    /// <summary>Whether the rest of the input has exactly this content hash; hashes are hexadecimal, so their letter case says nothing.</summary>
    public static async Task<bool> Matches(Stream input, IContentHash hash, string? digest, CancellationToken ct) =>
        Same(await Digest(input, hash, null, ct), digest);

    /// <summary>Copies a download body into its stage and fails unless the stage holds exactly the expected size and content hash.</summary>
    public static async Task VerifyBody(string path, long size, string digest, Stream body, IContentHash hash, FileStream stage, CancellationToken ct, Action? progress = null)
    {
        var actual = await Digest(body, hash, stage, ct, progress);
        stage.Flush(true);
        Check(path,size,digest,stage.Length,actual);
        stage.Position = 0;
    }

    private static void Check(string path,long size,string digest,long length,string actual)
    {
        if (length != size || !Same(actual, digest))
            throw new ItemFailedException(path, length != size ? TextKey.DownloadIncomplete : TextKey.DownloadHashMismatch, null);
    }

    private static bool Same(string actual, string? digest) => StringComparer.OrdinalIgnoreCase.Equals(actual, digest);
}
