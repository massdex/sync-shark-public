#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Checks the download once and keeps its private snapshot open through submission.</summary>
internal static class UpdateArtifact
{
    internal static async Task Copy(Stream source, Stream destination, AndroidRelease asset, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var buffer = MemoryPool<byte>.Shared.Rent();
        long remaining = asset.Size;
        int count;
        while ((count = await source.ReadAsync(buffer.Memory, token).ConfigureAwait(false)) > 0)
        {
            if (count > remaining) throw Invalid();
            var block = buffer.Memory[..count];
            hash.AppendData(block.Span);
            await destination.WriteAsync(block, token).ConfigureAwait(false);
            remaining -= count;
        }
        if (remaining != 0 || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Digest, StringComparison.OrdinalIgnoreCase))
            throw Invalid();
    }

    internal static async Task Verify(UpdateSelection updates, UpdateJob job, Func<Stream, Task> submit, CancellationToken token)
    {
        using var source = UpdateDownload.Open(updates, job);
        var context = Application.Context;
        var path = Path.Combine(context.CacheDir!.AbsolutePath, Guid.NewGuid().ToString("N") + ".apk");
        using var snapshot = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
            bufferSize: 0, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await Copy(source, snapshot, job.Asset, token);
        await Task.Run(() => UpdatePackageVerifier.Verify(context, path), token);
        token.ThrowIfCancellationRequested();
        if (!UpdateDownload.Complete(updates, job)) throw Invalid();
        snapshot.Position = 0;
        await submit(snapshot);
    }
}
