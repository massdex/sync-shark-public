using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

public sealed class LocalWrites
{
    /// <summary>Recycles this pair's abandoned stages without disturbing a live writer.</summary>
    public static async Task RecycleStagesAsync(PairDef pair, CancellationToken ct)
    {
        if (pair.Roots == null || StageNames.Pattern(pair.Id) is not {} pattern) return;
        try
        {
            using var root = DriveIdentity.Open(pair.LocalRoot, expectedRoot: LocalWalk.Expected(pair.Roots));
            foreach (var path in Directory.EnumerateFiles(pair.LocalRoot, pattern, SearchOption.TopDirectoryOnly))
            {
                if (!StageNames.IsStage(Path.GetFileName(path), pair.Id)) continue;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    LocalFacts expected;
                    using (var stage = NativeWrites.Open(path, LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.None))
                        expected = LocalNative.Facts(stage);
                    if (expected.IsFolder || expected.Size < 0 || Pointer(expected)) continue;
                    // The shell needs to reopen the path. RecycleAsync rechecks the facts from the exclusive handle.
                    await RecycleBin.RecycleAsync(path, expected, ct);
                }
                catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ItemFailedException or System.Runtime.InteropServices.COMException) { } // Busy, replaced or not recyclable: leave it in place.
            }
        }
        catch (Exception e) when (e is ChangedUnderneathException || LocalErrors.IsFileFailure(e)) { } // Missing or inaccessible root.
    }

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
                    if (!info.Folder || LocalNative.Facts(handle, info).Size < 0) throw new ChangedUnderneathException(full);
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
        try { return Open(FileShare.Read, null); }
        catch (IOException e) when (e.HResult == LocalErrors.SharingViolationHResult)
        { return Open(FileShare.ReadWrite | FileShare.Delete, e); }

        LocalReadStream Open(FileShare share, IOException? inUse)
        {
            using var meta = LocalNative.Open(target.Full, LocalNative.ReadAttributes, share);
            var file = LocalNative.ReadContent(meta, target.Full, share, out var facts, out var proof, inUse);
            try
            {
                if (facts != expected) throw new ChangedUnderneathException(path);
                // Content-Length: 0 has no final buffer to withhold; seal the empty image before submission.
                if (proof != null && facts.Size == 0) { proof.Verify(); file.Dispose(); return new(Stream.Null); }
                return new LocalReadStream(file, proof);
            }
            catch { proof?.Dispose(); file.Dispose(); throw; }
        }
    }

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
        var facts = LocalNative.Facts(source);
        if (facts.Size < 0 || facts != expected) throw new ChangedUnderneathException(from.Full);
        if (!caseOnly) Check(to.Full, null);
        NativeWrites.Rename(source, to.Parent, Path.GetFileName(to.Full));
        return LocalNative.Facts(source);
    }

    internal static async Task<string> Digest(Stream input, IContentHash hash, Stream? copy, CancellationToken ct, Action? progress = null)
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

    internal static bool Pointer(LocalFacts? facts) => facts is { IsFolder: false, Size: >= 0 } && LocalFacts.IsOnlineOnlyAttributes(facts.Cloud);

    internal static SafeFileHandle Hold(string path, uint access, LocalFacts? expected, FileShare share = FileShare.Read)
    {
        var held = NativeWrites.Open(path, access, share);
        try
        {
            var facts = LocalNative.Facts(held);
            if (facts.Size < 0 || facts != expected) throw new ChangedUnderneathException(path);
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    internal static async Task VerifyBody(string path, long size, string digest, Stream body, IContentHash hash, FileStream stage, CancellationToken ct, Action? progress = null)
    {
        var actual = await Digest(body, hash, stage, ct, progress);
        stage.Flush(true);
        if (stage.Length != size || !StringComparer.OrdinalIgnoreCase.Equals(digest, actual))
            throw new ItemFailedException(path, stage.Length != size ? TextKey.DownloadIncomplete : TextKey.DownloadHashMismatch, null);
        stage.Position = 0;
    }

    internal static async Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> canRemoveFolder, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        var before = new List<HeldInfo>();
        string spelling;
        SafeFileHandle stage;
        using (var root = LocalNative.Open(pair.LocalRoot, LocalNative.Traverse | LocalNative.ReadAttributes, FileShare.ReadWrite))
        using (var initial = new Target(pair, path, true, before))
        {
            spelling = LocalNative.FinalPath(initial.Parent);
            stage = NativeWrites.Open(StageNames.For(pair), LocalNative.WriteData | LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.None, create: true);
        }
        using var handle = stage;
        using var file = new FileStream(handle, FileAccess.Write);
        bool installed = false;
        try
        {
            await VerifyBody(path, source.Size, source.Hash!, body, hash, file, ct);
            File.SetLastWriteTimeUtc(handle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
            var after = new List<HeldInfo>();
            using var target = new Target(pair, path, ancestry: after);
            if (!before.Select(i => i.Identity).SequenceEqual(after.Select(i => i.Identity)) || spelling != LocalNative.FinalPath(target.Parent)) throw new ChangedUnderneathException(path);
            if (expected?.IsFolder == true && !await canRemoveFolder()) throw new ItemFailedException(target.Full, TextKey.FailKindDiffers, null);
            ct.ThrowIfCancellationRequested();
            if (expected is { IsFolder:false }) await Recycle(target, expected, ct, newHash); else Check(target.Full, null);
            NativeWrites.Rename(handle, target.Parent, Path.GetFileName(target.Full));
            installed = true;
            return LocalNative.Facts(handle);
        }
        finally { if (!installed) NativeWrites.Discard(handle); }
    }
}
