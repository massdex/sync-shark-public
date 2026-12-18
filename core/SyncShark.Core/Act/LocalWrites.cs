using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>The Windows local files: held parent handles, private recovery and exclusive download stages.</summary>
public sealed partial class LocalWrites(ILog? appLog = null) : ILocalFiles, ISelectedFolders
{
    LocalFacts ISelectedFolders.CreateChild(string directory,string name) => SelectedFiles.CreateChild(directory,name);
    void ISelectedFolders.RenameChild(string directory,string oldName,string name,LocalFacts expected) => SelectedFiles.RenameChild(directory,oldName,name,expected);

    /// <summary>Whether no other handle holds the stage: an exclusive open with delete access succeeds.</summary>
    bool ILocalFiles.MayMoveStage(PairDef pair, string path)
    {
        try { using var stage = NativeWrites.Open(Path.Combine(pair.LocalRoot, path), LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.None); return true; }
        catch (Exception e) when (LocalErrors.IsFileFailure(e)) { return false; } // Busy or gone: leave it in place.
    }

    internal string? RecoveryRoot { private get; init; }
    internal string? DriveImageRoot { private get; init; }

    Task<string?> ILocalFiles.ReadDesktopFixNamesAsync(string file, CancellationToken ct) =>
        LocalFileReads.ReadDesktopFixNamesAsync(file, ct);

    void ILocalFiles.DeleteDesktopFixNames(string file) => File.Delete(file);

    bool ILocalFiles.RootExists(string path) => LocalFileReads.RootExists(path);

    /// <summary>The volume serial, folder file id (including its high part for wide ids) and drive type from one root read.</summary>
    public (long Volume, string FileId, DriveType? Type) RootIdentity(string path)
    {
        var (local, type) = DriveIdentity.Read(path);
        DriveImages.ValidatePair(path,DriveImageRoot);
        var file = local.FileIdHigh is {} high ? FormattableString.Invariant($"{high}:{local.FileId}") : local.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (unchecked((long)local.VolumeSerialNumber), file, type);
    }

    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Visit(pairRoots, RecoveryRoot, clock.GetUtcNow().UtcDateTime.AddDays(-SettingsParser.Load().RecycleBinTrimDays), false, ct, appLog).Entries, ct);
    /// <inheritdoc/>
    public Func<IEnumerable<string>, CancellationToken, Task<IReadOnlySet<string>>> EmptyBin => (roots, ct) =>
        Task.Run(() => RecycleBin.Visit(roots, RecoveryRoot, null, false, ct, appLog).Entries, ct);
    /// <inheritdoc/>
    public Task<long> BinSizeAsync(IEnumerable<string> pairRoots, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Visit(pairRoots, RecoveryRoot, null, true, ct, appLog).Bytes, ct);

    internal static void CheckName(string path)
    {
        if (!PathNames.IsWindowsTransferPath(path)) throw new ItemFailedException(path, TextKey.FailNameForbidden, null);
    }
    void ILocalFiles.CheckName(string path) => CheckName(path);
    string ILocalFiles.LocalPath(string path) => PathNames.NormalizeRelative(path);

    LocalSeen? ILocalFiles.ResolveFolder(PairDef pair, string path)
    {
        CheckName(path);
        using var root = DriveIdentity.Open(pair.LocalRoot, expectedRoot: pair.Roots is { } ids ? LocalWalk.Expected(ids) : null);
        return PathNames.Resolve(pair.LocalRoot, path, LocalStat.Read, LocalStat.CheckAlternate);
    }

    LocalFacts? ILocalFiles.Read(PairDef pair, string path)
    {
        using var target = new Target(pair, PathNames.Composed(path));
        return target.Lookup(LocalStat.Read);
    }

    bool ILocalFiles.HasEntries(PairDef pair, string path, LocalFacts? unchanged)
    {
        using var target = new Target(pair, PathNames.Composed(path));
        if (unchanged == null) return target.Lookup(full => Directory.EnumerateFileSystemEntries(full).Any());
        Check(target, unchanged);
        return Directory.EnumerateFileSystemEntries(target.Full).Any();
    }

    LocalFacts ILocalFiles.Folder(PairDef pair, string path, LocalFacts? expected)
    {
        using var target = new Target(pair, PathNames.Composed(path), true);
        return Folder(target, expected);
    }

    LocalFacts ILocalFiles.Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly)
    {
        using var source = new Target(pair, PathNames.Composed(from));
        using var destination = new Target(pair, PathNames.Composed(to), true);
        return Move(source, destination, expected, caseOnly);
    }

    async Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
    {
        using var target = new Target(pair, PathNames.Composed(path));
        return await RecycleBin.RecycleAsync(target, expected, ct, newHash, RecoveryRoot);
    }

    // Hold the bound root and each non-link parent without delete sharing until the leaf operation finishes.
    internal sealed class Target : IDisposable
    {
        private readonly Stack<SafeFileHandle> parents = new();
        internal string Full { get; private set; }
        internal SafeFileHandle Parent => parents.Peek();
        internal Target(PairDef pair, string path, bool createParents = false, List<HeldInfo>? ancestry = null)
        {
            CheckName(path);
            Full = pair.LocalRoot;
            var root = pair.Roots ?? throw new ItemFailedException(path, TextKey.FailRootUnbound, null);
            parents.Push(DriveIdentity.Open(pair.LocalRoot, expectedRoot: LocalWalk.Expected(root)));
            try
            {
                var parts = path.Split('/');
                foreach (var component in parts.AsSpan()[..^1])
                {
                    Full = Path.Combine(Full, component);
                    if (createParents && Lookup(LocalStat.Read) == null) CreateDirectory(Full);
                    const uint access = LocalNative.Traverse | LocalNative.ReadAttributes;
                    var handle = createParents ? LocalNative.Open(Full, access, FileShare.ReadWrite) : Open(access, FileShare.ReadWrite);
                    parents.Push(handle);
                    var info = LocalNative.Info(handle);
                    if (!info.Folder || LocalNative.Facts(handle, info).Size < 0) throw new ChangedUnderneathException(Full);
                    ancestry?.Add(info);
                }
                Full = Path.Combine(Full, parts[^1]);
            }
            catch { Dispose(); throw; }
        }
        // After a definite miss, a read or open may try the other Unicode spelling once; mutations are never retried.
        internal T Lookup<T>(Func<string, T> read)
        {
            var original = Full;
            IOException? missing = null;
            try { if (read(original) is { } result) return result; }
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { missing = e; }
            var name = PathNames.Alternate(Path.GetFileName(original), LocalStat.CheckAlternate);
            if (name == null && missing != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(missing);
            if (name == null) return default!;
            Full = Path.Combine(Path.GetDirectoryName(original)!, name);
            var alternate = read(Full);
            if (alternate is null) Full = original;
            return alternate;
        }
        internal SafeFileHandle Open(uint access, FileShare share) => Lookup(full => NativeWrites.Open(full, access, share));
        public void Dispose() { while (parents.TryPop(out var p)) p.Dispose(); }
    }

    internal static void Check(Target target, LocalFacts? expected)
    {
        if (expected?.Size < 0 || target.Lookup(LocalStat.Read) != expected) throw new ChangedUnderneathException(target.Full);
    }

    /// <summary>Opens the file under its held parents; a read oplock proves the bytes did not change before the end.</summary>
    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
    {
        using var target = new Target(pair, PathNames.Composed(path));
        return SourceFile(path, expected, target);
    }

    internal static LocalReadStream SourceFile(string path, LocalFacts? expected, Target? target = null)
    {
        try { return Open(FileShare.Read, null); }
        catch (IOException e) when (e.HResult == LocalErrors.SharingViolationHResult)
        { return Open(FileShare.ReadWrite | FileShare.Delete, e); }

        LocalReadStream Open(FileShare share, IOException? inUse)
        {
            using var meta = target != null && inUse == null ? target.Open(LocalNative.ReadAttributes, share) : LocalNative.Open(target?.Full ?? path, LocalNative.ReadAttributes, share);
            var file = LocalNative.ReadContent(meta, target?.Full ?? path, share, out var facts, out var proof, inUse);
            try
            {
                if (facts != expected) throw new ChangedUnderneathException(path);
                // Content-Length: 0 has no final buffer to withhold; seal the empty image before submission.
                if (proof != null && facts.Size == 0) { proof.Verify(); file.Dispose(); return new(Stream.Null); }
                return new LocalReadStream(file, proof == null ? null : proof.Verify, proof);
            }
            catch { proof?.Dispose(); file.Dispose(); throw; }
        }
    }

    internal static void CreateDirectory(string full)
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
        Check(t, expected);
        if (expected != null) return expected.IsFolder ? expected : throw new ChangedUnderneathException(t.Full);
        CreateDirectory(t.Full);
        return LocalStat.Read(t.Full) is { IsFolder: true, Size: >= 0 } facts ? facts : throw new ChangedUnderneathException(t.Full);
    }

    internal static LocalFacts Move(Target from, Target to, LocalFacts? expected, bool caseOnly)
    {
        using var source = from.Open(LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.Read);
        var facts = LocalNative.Facts(source);
        if (facts.Size < 0 || facts != expected) throw new ChangedUnderneathException(from.Full);
        var name = Path.GetFileName(to.Full);
        if (!caseOnly) Check(to, null);
        else if (Path.GetFileName(from.Full) is var sourceName && PathNames.Composed(sourceName) != sourceName)
            name = PathNames.Alternate(name, LocalStat.CheckAlternate) ?? name;
        NativeWrites.Rename(source, to.Parent, name);
        return LocalNative.Facts(source);
    }

    internal static SafeFileHandle Hold(string path, uint access, LocalFacts? expected, FileShare share = FileShare.Read) =>
        Hold(NativeWrites.Open(path, access, share), path, expected);

    internal static SafeFileHandle Hold(SafeFileHandle held, string path, LocalFacts? expected)
    {
        try
        {
            var facts = LocalNative.Facts(held);
            if (facts.Size < 0 || facts != expected) throw new ChangedUnderneathException(path);
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    /// <summary>Stages exclusively beside the pair root, then renames the stage over the checked target under its held parents.</summary>
    public async Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        path = PathNames.Composed(path);
        var before = new List<HeldInfo>();
        string spelling;
        DownloadStage stage;
        using (var root = LocalNative.Open(pair.LocalRoot, LocalNative.Traverse | LocalNative.ReadAttributes, FileShare.ReadWrite))
        using (var initial = new Target(pair, path, true, before))
        {
            spelling = LocalNative.FinalPath(initial.Parent);
            stage = new DownloadStage(StageNames.For(pair), FileAccess.Write);
        }
        using (stage)
        {
            await ContentDigest.VerifyBody(path, source.Size, source.Hash!, body, hash, stage.File, ct);
            return await Install(pair,path,source,expected,replacing,ct,newHash,before,spelling,stage.Handle,stage.Publish);
        }
    }

    /// <inheritdoc/>
    public async Task<LocalFacts?> TryRestore(PairDef pair, string path, RemoteFacts source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash> newHash, Func<Task<bool>> replacing, CancellationToken ct)
    {
        path = PathNames.Composed(path);
        var before = new List<HeldInfo>();
        string spelling;
        FileStream? file;
        using (var initial = new Target(pair, path, true, before))
        {
            spelling = LocalNative.FinalPath(initial.Parent);
            file = await RecycleBin.Verified(initial.Parent, RecoveryRoot, copy, source, newHash, ct);
        }
        if (file == null) return null;
        using (file)
            return await Install(pair,path,source,expected,replacing,ct,newHash,before,spelling,file.SafeFileHandle,
                (parent, name) => NativeWrites.Rename(file.SafeFileHandle, parent, name));
    }

    private async Task<LocalFacts> Install(PairDef pair, string path, RemoteFacts source, LocalFacts? expected,
        Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash, List<HeldInfo> before,
        string spelling, SafeFileHandle handle, Action<SafeFileHandle, string> publish)
    {
        File.SetLastWriteTimeUtc(handle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
        var after = new List<HeldInfo>();
        using var target = new Target(pair, path, ancestry: after);
        if (!before.Select(i => i.Identity).SequenceEqual(after.Select(i => i.Identity)) || spelling != LocalNative.FinalPath(target.Parent)) throw new ChangedUnderneathException(path);
        if (expected != null)
        {
            Check(target, expected);
            var removed = await replacing();
            if (expected.IsFolder && !removed) throw new ItemFailedException(target.Full, TextKey.FailKindDiffers, null);
        }
        ct.ThrowIfCancellationRequested();
        if (expected is { IsFolder:false }) { await RecycleBin.RecycleAsync(target, expected, ct, newHash, RecoveryRoot); appLog.Result(nameof(ILocalFiles.Recycle), nameof(Outcome.Done), path, pair.Id); }
        else if (expected == null) Check(target, null);
        else if (LocalStat.Read(target.Full) != null) throw new ChangedUnderneathException(path);
        publish(target.Parent, Path.GetFileName(target.Full));
        return LocalNative.Facts(handle);
    }
}
