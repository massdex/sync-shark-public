#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Systems;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Applies checked sync effects to Android shared storage.</summary>
public sealed class LocalWrites(Context context, EngineSettings settings, ILog? appLog = null) : ILocalFiles, ISelectedFolders
{
    public PrivateBin Bin { get; } = new(FolderAccess.DataRoot(context), settings.RecycleBinTrimDays);

    LocalFacts ISelectedFolders.CreateChild(string directory,string name) =>
        LocalInventory.Read(FolderAccess.Create(directory,name)) is { IsFolder:true } child ? child : throw new ChangedUnderneathException(directory);

    void ISelectedFolders.RenameChild(string directory,string oldName,string name,LocalFacts expected) {
        if(!PathNames.IsSingleSegment(oldName) || !PathNames.IsSingleSegment(name))throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment));
        var parent=FolderAccess.DirectoryPath(directory);var child=Path.Combine(parent,oldName);
        if(!expected.IsFolder || LocalInventory.Read(child)!=expected)throw new ChangedUnderneathException(child);
        MoveFree(child,Path.Combine(parent,name));
    }

    string ILocalFiles.LocalPath(string path) => PathNames.NormalizeInventoryPath(path);

    public void CheckName(string path) => CheckedParts(path);

    internal static string[] CheckedParts(string path)
    {
        // Linux UAPI limits.h: NAME_MAX = 255 encoded bytes per component, excluding NUL (byte.MaxValue).
        const int nameMaxBytes = byte.MaxValue;
        var parts = path.Split('/');
        if (path.Contains('\0') || parts.Any(p => p is "" or "." or ".." || Encoding.UTF8.GetByteCount(p) > nameMaxBytes))
            throw new ItemFailedException(path, TextKey.FailNameForbidden, null);
        return parts;
    }

    LocalSeen? ILocalFiles.ResolveFolder(PairDef pair, string path)
    {
        try
        {
            CheckName(path);
            LocalInventory.CheckRoot(pair);
            var result = PathNames.Resolve(pair.LocalRoot, path, LocalInventory.Read, static name => CheckedParts(name));
            LocalInventory.CheckRoot(pair);
            return result;
        }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e) || e is ErrnoException or ChangedUnderneathException) { return null; }
    }

    internal static (string Path, LocalFacts? Facts) Target(PairDef pair, string path, bool parents = false, bool exact = false)
    {
        var parts = CheckedParts(exact ? path : PathNames.Composed(path));
        LocalInventory.CheckRoot(pair);
        var parent = string.Empty;
        for (var i = 0; ; i++)
        {
            var selected = PathNames.Child(parent, parts[i]);
            var facts = LocalInventory.Read(Path.Combine(pair.LocalRoot, selected));
            if (!exact && facts == null && PathNames.Alternate(parts[i], static name => CheckedParts(name)) is { } other &&
                LocalInventory.Read(Path.Combine(pair.LocalRoot, parent, other)) is { } alternate)
                (selected, facts) = (PathNames.Child(parent, other), alternate);
            if (i == parts.Length - 1) return (selected, facts);
            if (facts == null && !parents) return (path, null);
            if (facts == null)
            {
                var full = Path.Combine(pair.LocalRoot, selected);
                MakeFolder(full, allowExisting: true);
                facts = LocalInventory.Read(full);
            }
            if (facts is not { IsFolder: true, Size: >= 0 }) throw new ChangedUnderneathException(selected);
            parent = selected;
        }
    }

    public LocalFacts? Read(PairDef pair, string path) => Target(pair, path).Facts;

    internal static void Check(PairDef pair, string path, LocalFacts? expected) => Check(Target(pair, path, exact: true), path, expected);

    internal static void Check((string Path, LocalFacts? Facts) selected, string path, LocalFacts? expected)
    {
        if (expected?.Size < 0 || selected != (path, expected)) throw new ChangedUnderneathException(path);
    }

    public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null)
    {
        var selected = Target(pair, path);
        if (unchanged != null) Check(selected, selected.Path, unchanged);
        bool any = Directory.EnumerateFileSystemEntries(Path.Combine(pair.LocalRoot, selected.Path)).Any();
        if (unchanged != null) Check(pair, selected.Path, unchanged);
        return any;
    }

    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
    {
        var selected = Target(pair, path).Path;
        return UploadSource.Open(Path.Combine(pair.LocalRoot, selected), expected, () => Check(pair, selected, expected));
    }

    private static void MakeFolder(string full, bool allowExisting)
    {
        try { Os.Mkdir(full, (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)); }
        catch (ErrnoException e) when (e.Errno == OsConstants.Eexist)
        { if (!allowExisting) throw new ChangedUnderneathException(full, e); }
        catch (Exception e) when (FullVolume(e)) { throw new InsufficientSpaceException(e); }
        catch (ErrnoException e) when (e.Errno == OsConstants.Eacces || e.Errno == OsConstants.Eperm)
        { throw new ItemFailedException(full, TextKey.FailLocalInUseOrAccessDenied, e); }
    }

    public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected)
    {
        var selected = Target(pair, path, parents: true);
        Check(selected, selected.Path, expected);
        if (expected != null) return expected.IsFolder ? expected : throw new ChangedUnderneathException(path);
        MakeFolder(Path.Combine(pair.LocalRoot, selected.Path), allowExisting: false);
        return Target(pair, selected.Path, exact: true).Facts is { IsFolder: true } folder ? folder : throw new ChangedUnderneathException(path);
    }

    // bionic stdio.h (API 30): unlike rename(), RENAME_NOREPLACE cannot clobber a racing arrival.
    private const uint NoReplace = 1;
    [DllImport("libc", SetLastError = true)]
    private static extern int renameat2(int fromDir, string from, int toDir, string to, uint flags);

    internal static void MoveFree(string from, string to)
    {
        // Both paths are absolute: Linux ignores both directory descriptors.
        if (renameat2(-1, from, -1, to, NoReplace) == 0) return;
        int errno = Marshal.GetLastPInvokeError();
        if (errno == OsConstants.Einval)
        {
            try
            {
                using var occupied = Os.Lstat(to);
                throw new ChangedUnderneathException(to);
            }
            catch (ErrnoException e) when (e.Errno == OsConstants.Enoent)
            {
                // On mounts rejecting no-replace, a save after lstat can be overwritten.
                if (renameat2(-1, from, -1, to, 0) == 0) return;
                errno = Marshal.GetLastPInvokeError();
            }
        }
        var error = new Win32Exception(errno);
        if (errno == OsConstants.Eexist || errno == OsConstants.Enotempty || errno == OsConstants.Enoent)
            throw new ChangedUnderneathException(to, error);
        if (errno == OsConstants.Enospc) throw new InsufficientSpaceException(error);
        throw new IOException(error.Message, error);
    }

    internal static bool FullVolume(Exception e) => e is ErrnoException native ? native.Errno == OsConstants.Enospc :
        e is IOException io && (io.HResult == OsConstants.Enospc || io.InnerException is Win32Exception cause && cause.NativeErrorCode == OsConstants.Enospc);

    internal event Action<PairDef, string>? BeforeDirectoryMove;

    public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly)
    {
        var selected = Target(pair, from).Path;
        var target = Target(pair, to, parents: true);
        var source = Path.Combine(pair.LocalRoot, selected);
        var destination = Path.Combine(pair.LocalRoot, target.Path);
        Check(pair, selected, expected);
        if (expected == null) throw new ChangedUnderneathException(from);
        if (expected.IsFolder) BeforeDirectoryMove?.Invoke(pair, PathNames.Parent(target.Path));
        // On case-folded mounts the two spellings already name the same inode. A reserved stage hop
        // makes the final operation no-replace too; never rename over an unchecked arrival.
        if (caseOnly && target.Facts == expected)
        {
            var hop = StageNames.For(pair);
            MoveFree(source, hop);
            try { MoveFree(hop, destination); }
            catch { MoveFree(hop, source); throw; }
        }
        else MoveFree(source, destination);
        return Target(pair, target.Path, exact: true).Facts is {} moved && moved.FileId == expected.FileId ? moved : throw new ChangedUnderneathException(to);
    }

    /// <inheritdoc/>
    public Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) =>
        Bin.KeepAsync(pair, path, expected, ct);

    /// <inheritdoc/>
    public async Task<LocalFacts?> TryRestore(PairDef pair, string path, RemoteFacts source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash> newHash, Func<Task<bool>> replacing, CancellationToken ct)
    {
        using var body = await Bin.OpenAsync(copy, ct);
        if (body == null) return null;
        using var hash = newHash();
        try { return await Place(pair, path, source, expected, body, hash, replacing, ct, newHash); }
        catch (Exception e) when (body.Failure == e || e is ItemFailedException { Cause: TextKey.DownloadIncomplete or TextKey.DownloadHashMismatch }) { return null; }
    }

    public async Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        var selected = Target(pair, path, parents: true).Path;
        string target = Path.Combine(pair.LocalRoot, selected), stage = StageNames.For(pair);
        var parent = Path.GetDirectoryName(target)!;
        using var initial = Os.Lstat(parent)!;
        try
        {
            using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            var descriptor = UploadSource.DescriptorPath(output);
            var installed = false;
            try
            {
                await ContentDigest.VerifyBody(path, source.Size, source.Hash!, body, hash, output, ct);
                File.SetLastWriteTimeUtc(output.SafeFileHandle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
                Check(Target(pair, path), selected, expected);
                using var current = Os.Lstat(parent)!;
                if (initial.StDev != current.StDev || initial.StIno != current.StIno) throw new ChangedUnderneathException(path);
                if (expected is { IsFolder: false }) await replacing();
                else if (expected != null && !await replacing()) throw new ItemFailedException(path, TextKey.FailKindDiffers, null);
                ct.ThrowIfCancellationRequested();
                if (expected is { IsFolder: false }) { await Bin.KeepAsync(pair, path, expected, ct, selected); appLog.Result(nameof(Recycle), nameof(Outcome.Done), path, pair.Id); }
                Check(pair, selected, null);
                using var finalParent = Os.Lstat(parent)!;
                if (initial.StDev != finalParent.StDev || initial.StIno != finalParent.StIno ||
                    UploadSource.Stamp(descriptor) != UploadSource.Stamp(stage)) throw new ChangedUnderneathException(path);
                MoveFree(stage, target);
                installed = true;
                var facts = Target(pair, selected, exact: true).Facts;
                return facts is not null && facts.FileId == UploadSource.Stamp(descriptor).Inode
                    ? facts : throw new ChangedUnderneathException(path);
            }
            finally
            {
                if (!installed && File.Exists(stage) && UploadSource.Stamp(stage) == UploadSource.Stamp(descriptor)) File.Delete(stage);
            }
        }
        catch (Exception e) when (FullVolume(e)) { throw new InsufficientSpaceException(e); }
    }

    bool ILocalFiles.RootExists(string path) => Core.Act.LocalFileReads.RootExists(path);

    /// <inheritdoc/>
    public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) {
        var (volume, file) = LocalInventory.RootIdentity(path);
        return (volume, file, null);
    }

    Task<string?> ILocalFiles.ReadDesktopFixNamesAsync(string file, CancellationToken ct) =>
        Core.Act.LocalFileReads.ReadDesktopFixNamesAsync(file, ct);

    void ILocalFiles.DeleteDesktopFixNames(string file) => File.Delete(file);

    /// <inheritdoc/>
    public Func<IEnumerable<string>, CancellationToken, Task<IReadOnlySet<string>>> EmptyBin => (_,ct) => Bin.EmptyAsync(ct);
    /// <inheritdoc/>
    public Task<long> BinSizeAsync(IEnumerable<string> pairRoots, CancellationToken ct) => Bin.SizeAsync(ct);

    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => Bin.TrimAsync(clock, ct);
    // The host has drained this pair's transfers; Android cannot check other apps' open handles.
    bool ILocalFiles.MayMoveStage(PairDef pair, string path) => true;
}
