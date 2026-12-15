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

    public void CheckName(string path)
    {
        // Linux UAPI limits.h: NAME_MAX = 255 encoded bytes per component, excluding NUL (byte.MaxValue).
        const int nameMaxBytes = byte.MaxValue;
        if (path.Contains('\0') || path.Split('/').Any(p => p is "" or "." or ".." || Encoding.UTF8.GetByteCount(p) > nameMaxBytes))
            throw new ItemFailedException(path, TextKey.FailNameForbidden, null);
    }

    private string Target(PairDef pair, string path, bool parents = false)
    {
        CheckName(path);
        LocalInventory.CheckRoot(pair);
        foreach (string parent in PathNames.Ancestors(path).Reverse())
        {
            var facts = LocalInventory.Read(pair, parent);
            if (facts == null && parents) MakeFolder(Path.Combine(pair.LocalRoot, parent), allowExisting: true);
            else if (facts == null) continue;
            if ((facts ?? LocalInventory.Read(pair, parent)) is not { IsFolder: true, Size: >= 0 })
                throw new ChangedUnderneathException(parent);
        }
        return Path.Combine(pair.LocalRoot, path);
    }

    public LocalFacts? Read(PairDef pair, string path)
    {
        Target(pair, path);
        return LocalInventory.Read(pair, path);
    }

    internal void Check(PairDef pair, string path, LocalFacts? expected)
    {
        if (expected?.Size < 0 || Read(pair, path) != expected) throw new ChangedUnderneathException(path);
    }

    public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null)
    {
        var full = Target(pair, path);
        if (unchanged != null) Check(pair, path, unchanged);
        bool any = Directory.EnumerateFileSystemEntries(full).Any();
        if (unchanged != null) Check(pair, path, unchanged);
        return any;
    }

    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) =>
        UploadSource.Open(Target(pair, path), expected, () => Check(pair, path, expected));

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
        var full = Target(pair, path, parents: true);
        Check(pair, path, expected);
        if (expected != null) return expected.IsFolder ? expected : throw new ChangedUnderneathException(path);
        MakeFolder(full, allowExisting: false);
        return Read(pair, path) is { IsFolder: true } folder ? folder : throw new ChangedUnderneathException(path);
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
        var source = Target(pair, from);
        var destination = Target(pair, to, parents: true);
        Check(pair, from, expected);
        if (expected == null) throw new ChangedUnderneathException(from);
        if (expected.IsFolder) BeforeDirectoryMove?.Invoke(pair, PathNames.Parent(to));
        // On case-folded mounts the two spellings already name the same inode. A reserved stage hop
        // makes the final operation no-replace too; never rename over an unchecked arrival.
        if (caseOnly && Read(pair, to) == expected)
        {
            var hop = StageNames.For(pair);
            MoveFree(source, hop);
            try { MoveFree(hop, destination); }
            catch { MoveFree(hop, source); throw; }
        }
        else MoveFree(source, destination);
        return Read(pair, to) is {} moved && moved.FileId == expected.FileId ? moved : throw new ChangedUnderneathException(to);
    }

    public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) =>
        Bin.KeepAsync(this, pair, path, expected, ct);

    public async Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null)
    {
        string target = Target(pair, path, parents: true), stage = StageNames.For(pair);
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
                Check(pair, path, expected);
                using var current = Os.Lstat(parent)!;
                if (initial.StDev != current.StDev || initial.StIno != current.StIno) throw new ChangedUnderneathException(path);
                if (expected is { IsFolder: false }) await replacing();
                else if (expected != null && !await replacing()) throw new ItemFailedException(path, TextKey.FailKindDiffers, null);
                ct.ThrowIfCancellationRequested();
                if (expected is { IsFolder: false }) { await Recycle(pair, path, expected, ct, newHash); appLog.Result(nameof(Recycle), nameof(Outcome.Done), path, pair.Id); }
                Check(pair, path, null);
                using var finalParent = Os.Lstat(parent)!;
                if (initial.StDev != finalParent.StDev || initial.StIno != finalParent.StIno ||
                    UploadSource.Stamp(descriptor) != UploadSource.Stamp(stage)) throw new ChangedUnderneathException(path);
                MoveFree(stage, target);
                installed = true;
                var facts = Read(pair, path);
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
    public Func<CancellationToken, Task> EmptyBin => Bin.EmptyAsync;

    public Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => Bin.TrimAsync(clock, ct);
    // The host has drained this pair's transfers; Android cannot check other apps' open handles.
    bool ILocalFiles.MayMoveStage(PairDef pair, string path) => true;
}
