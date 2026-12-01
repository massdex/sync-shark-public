using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

public sealed class LocalWrites
{
    internal static void CheckName(string path)
    {
        if (!PathNames.IsWindowsTransferPath(path)) throw new ItemFailedException(path, TextKey.FailNameForbidden, null);
    }

    // Hold the bound root and each non-link parent without delete sharing until the leaf operation finishes.
    internal sealed class Target : IDisposable
    {
        private readonly Stack<SafeFileHandle> parents = new();
        internal string Full { get; }
        internal SafeFileHandle Parent => parents.Peek();
        internal Target(PairDef pair, string path, bool createParents = false, List<HeldInfo>? ancestry = null)
        {
            CheckName(path);
            Full = Path.Combine(pair.LocalRoot, path);
            var root = pair.Roots ?? throw new ItemFailedException(path, TextKey.FailRootUnbound, null);
            parents.Push(DriveIdentity.Open(pair.LocalRoot, expectedRoot: LocalWalk.Expected(root)));
            try
            {
                foreach (var dir in PathNames.Ancestors(path).Reverse())
                {
                    var full = Path.Combine(pair.LocalRoot, dir);
                    if (createParents && LocalStat.Read(full) == null) CreateDirectory(full);
                    var handle = LocalNative.Open(full, LocalNative.Traverse | LocalNative.ReadAttributes, FileShare.ReadWrite);
                    parents.Push(handle);
                    var info = LocalNative.Info(handle);
                    if (!info.Folder || LocalNative.IsLink(info.Attributes)) throw new ChangedUnderneathException(full);
                    ancestry?.Add(info);
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { while (parents.TryPop(out var p)) p.Dispose(); }
    }

    internal static void Check(string full, LocalFacts? expected)
    {
        if (expected?.Size < 0 || LocalStat.Read(full) != expected) throw new ChangedUnderneathException(full);
    }

    internal static LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
    {
        using var target = new Target(pair, path);
        using var meta = LocalNative.Open(target.Full, LocalNative.ReadAttributes, FileShare.Read);
        var file = LocalNative.ReadContent(meta, target.Full, FileShare.Read, out var info);
        if (Facts(info) == expected) return new(file);
        file.Dispose(); throw new ChangedUnderneathException(path);
    }

    internal static LocalFacts Facts(HeldInfo i) => new(i.Folder, unchecked((long)i.Identity.FileId), i.Folder ? 0 : i.Size, i.Folder ? 0 : i.Modified.UtcTicks);

    private static void CreateDirectory(string full)
    {
        if (!NativeWrites.CreateDirectoryW(DriveIdentity.ToExtendedWindowsPath(full), IntPtr.Zero))
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (error == LocalErrors.ErrorAlreadyExists) throw new ChangedUnderneathException(full);
            throw LocalNative.Native(error);
        }
    }

    internal static LocalFacts Folder(Target t, LocalFacts? expected)
    {
        Check(t.Full, expected);
        if (expected != null) return expected.IsFolder ? expected : throw new ChangedUnderneathException(t.Full);
        CreateDirectory(t.Full);
        return LocalStat.Read(t.Full) is { IsFolder: true, Size: >= 0 } facts ? facts : throw new ChangedUnderneathException(t.Full);
    }

    internal static async Task Recycle(Target t, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        if (!await RecycleBin.RecycleAsync(t.Full, expected, ct, newHash)) throw new ItemFailedException(t.Full, TextKey.RecycleFailed, null);
    }

    internal static LocalFacts Move(Target from, Target to, LocalFacts? expected, bool caseOnly)
    {
        using var source = NativeWrites.Open(from.Full, LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.Read);
        var i = LocalNative.Info(source);
        if (Facts(i) != expected || LocalNative.Classify(source, i.Attributes) != null) throw new ChangedUnderneathException(from.Full);
        if (!caseOnly) Check(to.Full, null);
        NativeWrites.Rename(source, to.Parent, Path.GetFileName(to.Full));
        return Facts(LocalNative.Info(source));
    }

    internal static async Task<string> Digest(Stream input, IContentHash hash, Stream? copy, CancellationToken ct)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(EngineSettings.StreamCopyBufferBytes);
        try
        {
            int n;
            while ((n = await input.ReadAsync(buffer.AsMemory(), ct)) != 0)
            {
                hash.Append(buffer.AsSpan(0, n));
                if (copy != null) await copy.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            return hash.Finish();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static async Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> canRemoveFolder, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        var before = new List<HeldInfo>();
        string spelling;
        SafeFileHandle stage;
        // holds the pair root against rename until the stage exists (Target's attributes-only handle does not)
        using (var root = LocalNative.Open(pair.LocalRoot, LocalNative.Traverse | LocalNative.ReadAttributes, FileShare.ReadWrite))
        using (var initial = new Target(pair, path, true, before))
        {
            spelling = IdentityPaths.FinalPath(initial.Parent);
            stage = NativeWrites.Open(StageNames.For(pair.LocalRoot), LocalNative.WriteData | LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.None, create: true);
        }
        using var handle = stage;
        using var file = new FileStream(handle, FileAccess.Write);
        bool installed = false;
        try
        {
            var digest = await Digest(body, hash, file, ct);
            file.Flush(true);
            if (file.Length != source.Size || !StringComparer.OrdinalIgnoreCase.Equals(digest, source.Hash))
                throw new ItemFailedException(path, file.Length != source.Size ? TextKey.DownloadIncomplete : TextKey.DownloadHashMismatch, null);
            File.SetLastWriteTimeUtc(handle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
            var after = new List<HeldInfo>();
            using var target = new Target(pair, path, ancestry: after);
            if (!before.Select(i => i.Identity).SequenceEqual(after.Select(i => i.Identity)) || spelling != IdentityPaths.FinalPath(target.Parent)) throw new ChangedUnderneathException(path);
            if (expected?.IsFolder == true && !await canRemoveFolder()) throw new ItemFailedException(target.Full, TextKey.FailKindDiffers, null);
            ct.ThrowIfCancellationRequested();
            if (expected != null) await Recycle(target, expected, ct, newHash); else Check(target.Full, null);
            NativeWrites.Rename(handle, target.Parent, Path.GetFileName(target.Full));
            installed = true;
            return Facts(LocalNative.Info(handle));
        }
        finally { if (!installed) NativeWrites.Discard(handle); }
    }
}
