using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>The Windows local files: held parent handles, private recovery and exclusive download stages.</summary>
// One ILocalFiles implementation: every member works on a target held through its parents, so a split would hand those handles between types.
public sealed partial class LocalWrites(ILog? appLog = null) : ILocalFiles, ISelectedFiles
{
    LocalFacts ISelectedFiles.CreateChild(string directory,string name) => SelectedFiles.CreateChild(directory,name);
    void ISelectedFiles.RenameChild(string directory,string oldName,string name,LocalFacts expected) => SelectedFiles.RenameChild(directory,oldName,name,expected);
    Task<(LocalFacts Facts, LocalReadStream? Body)?> ISelectedFiles.Read(string source,CancellationToken ct) => Task.FromResult(SelectedFiles.Read(source));
    IDisposable? ISelectedFiles.Hold(string folder,LocalFacts? expected) => SelectedFiles.Hold(folder,expected);
    Task<string> ISelectedFiles.Export(string directory,string name,Func<FileStream,Task> fill,CancellationToken ct) => SelectedFiles.Export(directory,name,fill,ct,
        PathNames.RelativeUnderLocalRoot(DriveImageRoot ?? DriveImages.Root,directory)==null ? DownloadNotes : null,appLog); // The files of a mounted drive are not downloads by hand.

    /// <summary>Whether no other handle holds the stage: an exclusive open with delete access succeeds.</summary>
    bool ILocalFiles.MayMoveStage(PairDef pair, string path)
    {
        try
        {
            using var stage = NativeWrites.Open(Path.Combine(pair.LocalRoot, path), LocalNative.ReadAttributes | LocalNative.DeleteAccess, FileShare.None);
            return true;
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e)) { return false; } // Busy or gone: leave it in place.
    }

    internal string? RecoveryRoot { private get; init; }
    internal string? DriveImageRoot { private get; init; }
    internal string DownloadNotes { private get; init; } = ResourceNames.DownloadNotes(ResourceNames.DatabasePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
    internal Func<(long Blocks, long BlockBytes)>? FreeSpace { private get; init; }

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
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Visit(pairRoots, RecoveryRoot, null, AppSettings.TrimCutoff(clock, days), false, ct, appLog, BinMoved).Entries, ct);
    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> LimitBinAsync(IEnumerable<string> pairRoots, long bytes, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Limit(pairRoots, RecoveryRoot, bytes, ct, appLog, BinMoved), ct);
    /// <inheritdoc/>
    public Func<IEnumerable<string>, string?, IReadOnlySet<string>?, CancellationToken, Task<IReadOnlySet<string>>> EmptyBin => (roots, folder, listed, ct) =>
        Task.Run(() => listed == null ? RecycleBin.List(roots, RecoveryRoot, folder, ct, appLog) : RecycleBin.Visit(roots, RecoveryRoot, folder, null, false, ct, appLog, BinMoved, listed).Entries, ct);
    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> BinFoldersAsync(IEnumerable<string> pairRoots, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Folders(pairRoots, RecoveryRoot, ct, appLog), ct);
    /// <inheritdoc/>
    public string ShownBin(string folder) => RecycleBin.Shown(folder);
    /// <inheritdoc/>
    public Task<long> BinSizeAsync(IEnumerable<string> pairRoots, string folder, CancellationToken ct) =>
        Task.Run(() => RecycleBin.Visit(pairRoots, RecoveryRoot, folder, null, true, ct, appLog, null).Bytes, ct);
    /// <inheritdoc/>
    public Action<string, long>? BinMoved { private get; set; }

    /// <inheritdoc/>
    public bool MakeRoom(PairDef pair, long bytes, CancellationToken ct)
    {
        using var stage = new HeldTarget(pair, Path.GetFileName(StageNames.For(pair)));
        return RecycleBin.MakeRoom(stage, RecoveryRoot, bytes, FreeSpace, ct, appLog, BinMoved);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> IgnoredByDropboxAsync(PairDef pair, CancellationToken ct) => DropboxIgnored.ListAsync(pair, ct);

    internal static void CheckName(string path)
    {
        if (!WindowsNames.IsWindowsTransferPath(path)) throw new ItemFailedException(path, TextKey.FailNameForbidden, null);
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
        using var target = new HeldTarget(pair, PathNames.Composed(path));
        return target.Lookup(LocalStat.Read);
    }

    bool ILocalFiles.HasEntries(PairDef pair, string path, LocalFacts? unchanged)
    {
        using var target = new HeldTarget(pair, PathNames.Composed(path));
        if (unchanged == null) return target.Lookup(full => Directory.EnumerateFileSystemEntries(full).Any());
        Check(target, unchanged);
        return Directory.EnumerateFileSystemEntries(target.Full).Any();
    }

    LocalFacts ILocalFiles.Folder(PairDef pair, string path, LocalFacts? expected)
    {
        using var target = new HeldTarget(pair, PathNames.Composed(path), true);
        return Folder(target, expected);
    }

    LocalFacts ILocalFiles.Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly)
    {
        using var source = new HeldTarget(pair, PathNames.Composed(from));
        using var destination = new HeldTarget(pair, PathNames.Composed(to), true);
        return Move(source, destination, expected, caseOnly);
    }

    async Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
    {
        using var target = new HeldTarget(pair, PathNames.Composed(path));
        return await RecycleBin.RecycleAsync(target, expected, ct, newHash, RecoveryRoot, appLog, BinMoved);
    }

    async Task ILocalFiles.RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct)
    {
        using var target = new HeldTarget(pair, PathNames.Composed(path));
        if (await RecycleBin.RecycleAsync(target, expected, ct, null, RecoveryRoot, appLog, BinMoved, emptied: true) == null) throw new ChangedUnderneathException(target.Full);
    }

    internal static void Check(HeldTarget target, LocalFacts? expected)
    {
        if (expected?.Size < 0 || target.Lookup(LocalStat.Read) != expected) throw new ChangedUnderneathException(target.Full);
    }

    /// <summary>Opens the file under its held parents; a read oplock proves the bytes did not change before the end.</summary>
    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
    {
        using var target = new HeldTarget(pair, PathNames.Composed(path));
        return SourceFile(path, expected, target);
    }

    internal static LocalReadStream SourceFile(string path, LocalFacts? expected, HeldTarget? target = null)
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
                var version = (path, LocalNative.Changed(meta));
                // Content-Length: 0 has no final buffer to withhold; seal the empty image before submission.
                if (proof != null && facts.Size == 0)
                {
                    proof.Verify();
                    file.Dispose();
                    return new(Stream.Null, version: version);
                }
                return new LocalReadStream(file, proof == null ? null : proof.Verify, proof, version);
            }
            catch
            {
                proof?.Dispose();
                file.Dispose();
                throw;
            }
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

    internal static LocalFacts Folder(HeldTarget t, LocalFacts? expected)
    {
        Check(t, expected);
        if (expected != null) return expected.IsFolder ? expected : throw new ChangedUnderneathException(t.Full);
        CreateDirectory(t.Full);
        return LocalStat.Read(t.Full) is { IsFolder: true, Size: >= 0 } facts ? facts : throw new ChangedUnderneathException(t.Full);
    }

    internal static LocalFacts Move(HeldTarget from, HeldTarget to, LocalFacts? expected, bool caseOnly)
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

    internal static SafeFileHandle Hold(SafeFileHandle held, string path, LocalFacts? expected) => Hold(held, path, expected, out _);
    internal static SafeFileHandle Hold(SafeFileHandle held, string path, LocalFacts? expected, out (string Rev, string Hash, long Size)? version)
    {
        try
        {
            var facts = LocalNative.Facts(held, LocalNative.Info(held), out _, out version, false);
            if (facts.Size < 0 || facts != expected) throw new ChangedUnderneathException(path);
            return held;
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    private static HeldTarget OpenDestination(PairDef pair, string path, LocalFacts? expected, List<HeldInfo> before)
    {
        try { return new HeldTarget(pair, path, expected == null, before); }
        catch (IOException e) when (expected != null && LocalErrors.Missing(e.HResult)) { throw new ChangedUnderneathException(path, e); }
    }

    /// <summary>Stages exclusively beside the pair root, then renames the stage over the checked target under its held parents.</summary>
    public async Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null, Action<long>? progress = null)
    {
        path = PathNames.Composed(path);
        var before = new List<HeldInfo>();
        string spelling;
        DownloadStage stage;
        using (var initial = OpenDestination(pair, path, expected, before))
        {
            spelling = IdentityPaths.FinalPath(initial.Parent);
            // The replaced version moves to the bin on the same volume, so only the new one needs room.
            Check(initial, expected);
            if (!RecycleBin.MakeRoom(initial, RecoveryRoot, source.Size, FreeSpace, ct, appLog, BinMoved, expected, newHash))
                throw new ItemFailedException(path, TextKey.FailLocalNoSpace, null);
            stage = new DownloadStage(StageNames.For(pair), FileAccess.Write);
        }
        using (stage)
        {
            await ContentDigest.VerifyBody(path, source.Size, source.Hash!, body, hash, stage.File, ct, () => progress?.Invoke(stage.File.Position));
            return await Install(pair,path,source,expected,replacing,ct,newHash,before,spelling,stage.Handle,stage.Publish);
        }
    }

    /// <inheritdoc/>
    public async Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct)
    {
        path = PathNames.Composed(path);
        var before = new List<HeldInfo>();
        string spelling;
        (FileStream File, string Folder)? verified;
        using (var initial = OpenDestination(pair, path, expected, before))
        {
            spelling = IdentityPaths.FinalPath(initial.Parent);
            verified = await RecycleBin.Verified(initial.Parent, RecoveryRoot, copy, source, newHash, ct);
        }
        if (verified is not {} found) return null;
        using var file = found.File;
        var restored = await Install(pair,path,source,expected,replacing,ct,newHash,before,spelling,file.SafeFileHandle, (parent, name) => NativeWrites.Rename(file.SafeFileHandle, parent, name));
        BinMoved?.Invoke(found.Folder, -restored.Facts.Size);
        return restored;
    }

    private async Task<(LocalFacts Facts, string? Kept)> Install(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected,
        Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash, List<HeldInfo> before,
        string spelling, SafeFileHandle handle, Action<SafeFileHandle, string> publish)
    {
        if (source != null) File.SetLastWriteTimeUtc(handle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
        var after = new List<HeldInfo>();
        using var target = new HeldTarget(pair, path, ancestry: after);
        if (!before.Select(i => i.Identity).SequenceEqual(after.Select(i => i.Identity)) || spelling != IdentityPaths.FinalPath(target.Parent)) throw new ChangedUnderneathException(path);
        if (expected != null)
        {
            Check(target, expected);
            var removed = await replacing();
            if (expected.IsFolder && !removed) throw new ItemFailedException(target.Full, TextKey.FailKindDiffers, null);
        }
        ct.ThrowIfCancellationRequested();
        (string Entry, string Path)? kept = null;
        if (expected is { IsFolder:false })
        {
            kept = await RecycleBin.RecycleAsync(target, expected, ct, newHash, RecoveryRoot, appLog, BinMoved);
            appLog.Result(nameof(ILocalFiles.Recycle), nameof(Outcome.Done), path, pair.Id);
        }
        else if (expected == null) Check(target, null);
        else if (LocalStat.Read(target.Full) != null) throw new ChangedUnderneathException(path);
        publish(target.Parent, Path.GetFileName(target.Full));
        return (LocalNative.Facts(handle), kept?.Entry);
    }
}
