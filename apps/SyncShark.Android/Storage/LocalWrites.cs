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
public sealed class LocalWrites(Context context, EngineSettings settings, ILog? appLog = null) : ILocalFiles, ISelectedFiles
{
    public PrivateBin Bin { get; } = new(FolderAccess.DataRoot(context), appLog);
    /// <summary>Beside the app's database; a test whose database lies elsewhere sets its own.</summary>
    internal string DownloadNotes { private get; set; } = ResourceNames.DownloadNotes(ResourceNames.DatabasePath(FolderAccess.DataRoot(context)));

    LocalFacts ISelectedFiles.CreateChild(string directory, string name) =>
        LocalInventory.Read(FolderAccess.Create(directory, name)) is { IsFolder: true } child ? child : throw new ChangedUnderneathException(directory);

    void ISelectedFiles.RenameChild(string directory, string oldName, string name, LocalFacts expected)
    {
        if (!PathNames.IsSingleSegment(oldName) || !PathNames.IsSingleSegment(name)) throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment));
        var parent = FolderAccess.DirectoryPath(directory);
        var child = Path.Combine(parent, oldName);
        if (!expected.IsFolder || LocalInventory.Read(child) != expected) throw new ChangedUnderneathException(child);
        MoveFree(child, Path.Combine(parent, name));
    }

    string? ISelectedFiles.Source(string given) => SelectedFiles.Source(given);

    Task<(LocalFacts Facts, LocalReadStream? Body)?> ISelectedFiles.Read(string source, CancellationToken ct) => SelectedFiles.Read(source, ct);

    IDisposable? ISelectedFiles.Hold(string folder, LocalFacts? expected)
    {
        if (expected != null) SelectedFiles.Check(folder, expected);
        return null;
    }

    Task<string> ISelectedFiles.Export(string directory, string name, Func<FileStream, Task> fill, CancellationToken ct) =>
        SelectedFiles.Export(directory, name, fill, DownloadNotes, appLog, ct);

    string ILocalFiles.LocalPath(string path) => PathNames.NormalizeInventoryPath(path);

    public void CheckName(string path) => CheckedParts(path);

    // Linux UAPI limits.h: NAME_MAX = 255 encoded bytes per component, excluding NUL (byte.MaxValue).
    private const int NameMaxBytes = byte.MaxValue;

    internal static string[] CheckedParts(string path)
    {
        var parts = path.Split('/');
        if (path.Contains('\0') || RelativePaths.IsRespelled(path) || parts.Any(p => p is "" or "." or ".." || Encoding.UTF8.GetByteCount(p) > NameMaxBytes))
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
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e) || e is ChangedUnderneathException) { return null; }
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
        catch (ErrnoException e) { throw StatxMetadata.Failure(full, e.Errno); }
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
            if (StatxMetadata.TryRead(to, out _)) throw new ChangedUnderneathException(to);
            // On mounts rejecting no-replace, a save after this look can be overwritten.
            if (renameat2(-1, from, -1, to, 0) == 0) return;
            errno = Marshal.GetLastPInvokeError();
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
        // On case-folded mounts the two spellings already name the same inode. The hop makes the final operation
        // no-replace too; never rename over an unchecked arrival. Its name holds the final spelling, so the next
        // walk finishes a rename that a process death cut off.
        if (caseOnly && target.Facts == expected)
        {
            var hop = Path.Combine(Path.GetDirectoryName(destination)!, HopName(Path.GetFileName(destination)));
            MoveFree(source, hop);
            try { MoveFree(hop, destination); }
            catch { MoveFree(hop, source); throw; }
        }
        else MoveFree(source, destination);
        return Target(pair, target.Path, exact: true).Facts is {} moved && moved.FileId == expected.FileId ? moved : throw new ChangedUnderneathException(to);
    }

    /// <summary>The temporary name a capitals-only rename to <paramref name="name"/> passes through, in the same folder. It fits NAME_MAX for
    /// every name that does: a long name gives up its last characters to the ending. The store, not the temporary name, keeps the final one.</summary>
    internal string HopName(string name)
    {
        var room = NameMaxBytes - Encoding.UTF8.GetByteCount(settings.CaseRenameSuffix);
        int bytes = 0, end = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if ((bytes += rune.Utf8SequenceLength) > room) break;
            end += rune.Utf16SequenceLength;
        }
        return PathNames.CaseRenamePath(name[..end], settings.CaseRenameSuffix);
    }

    /// <summary>Whether the name has the ending of a temporary name; that alone does not make it the app's.</summary>
    internal bool IsHopName(string name) => PathNames.CaseHopOf(name, settings.CaseRenameSuffix) != null;

    /// <summary>Gives the app's own cut-off capitals-only rename its final name and returns the name the item now has. When the rename
    /// fails, the item keeps the hop name and is observed under it, so it never counts as deleted.</summary>
    internal string FinishRename(PairDef pair, string folder, string name, string final)
    {
        var full = Path.Combine(pair.LocalRoot, folder);
        var from = Path.Combine(full, name);
        try
        {
            MoveFree(from, Path.Combine(full, final));
            appLog.Result(nameof(FinishRename), nameof(Outcome.Done), PathNames.Child(folder, final), pair.Id);
            return final;
        }
        catch (Exception e) when (e is ChangedUnderneathException or InsufficientSpaceException || LocalErrors.IsManagedIoFailure(e))
        {
            appLog.Result(nameof(FinishRename), e.GetType().Name, PathNames.Child(folder, name), pair.Id, e);
            return Path.Exists(from) ? name : final; // Gone: the running rename finished it first.
        }
    }

    /// <inheritdoc/>
    public Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) =>
        Bin.KeepAsync(pair, path, expected, ct, newHash: newHash);

    /// <inheritdoc/>
    public bool TakesFoldersApart => true;

    /// <inheritdoc/>
    public Task RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct) => Bin.KeepAsync(pair, path, expected, ct, emptied: true);

    /// <inheritdoc cref="PrivateBin.DeleteVersionAsync"/>
    public Task DeleteVersionAsync(PairDef pair, string path, LocalFacts expected, string content, IContentHash hash, Func<Action, Task> confirm, CancellationToken ct) =>
        PrivateBin.DeleteVersionAsync(pair, path, expected, content, hash, confirm, ct);

    /// <inheritdoc/>
    public async Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct)
    {
        if (await Bin.OpenAsync(copy, source != null, ct) is not {} opened) return null;
        using var body = opened.Body;
        using var hash = source == null ? null : newHash!();
        try
        {
            return await Place(pair, path, source?.Size ?? opened.Facts.Size, expected,
                Stage, replacing, copy.Entry, ct, newHash);
        }
        catch (Exception e) when (body.Failure != null || e is ItemFailedException { Cause: TextKey.DownloadIncomplete or TextKey.DownloadHashMismatch }) { return null; }
        // Without room the normal download follows, and it may then make room from this copy too. No download follows for a version known by its entry alone.
        catch (ItemFailedException e) when (source != null && e.Cause == TextKey.FailLocalNoSpace) { return null; }

        async Task Stage(FileStream stage)
        {
            await (source == null ? PrivateBin.CopyVersion(path, body, opened.Facts, stage, ct) : Download(path, source, body, hash!, stage, null, ct));
            body.Dispose(); // Lets go of the bin: what stands in the way goes into it next.
        }
    }

    /// <inheritdoc/>
    public Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null, Action<long>? progress = null) =>
        Place(pair, path, source.Size, expected, stage => Download(path, source, body, hash, stage, progress, ct), replacing, null, ct, newHash);

    private static async Task Download(string path, RemoteFacts source, Stream body, IContentHash hash, FileStream stage, Action<long>? progress, CancellationToken ct)
    {
        await ContentDigest.VerifyBody(path, source.Size, source.Hash!, body, hash, stage, ct, () => progress?.Invoke(stage.Position));
        File.SetLastWriteTimeUtc(stage.SafeFileHandle, DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime);
    }

    // write fills the stage with a whole version of this size and its time. A restore reads it from the bin entry named by reading; room is never made from that entry.
    private async Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, long size, LocalFacts? expected, Func<FileStream, Task> write,
        Func<Task<bool>> replacing, string? reading, CancellationToken ct, Func<IContentHash>? newHash)
    {
        var selected = Target(pair, path, parents: true).Path;
        string target = Path.Combine(pair.LocalRoot, selected), stage = StageNames.For(pair);
        var parent = Path.GetDirectoryName(target)!;
        var initial = StatxMetadata.Identity(parent);
        // The replaced version is copied to the bin while the new one is still staged, so both must fit.
        if (!await Bin.MakeRoomAsync(parent, size + (expected is { IsFolder: false } old ? old.Size : 0), ct, reading))
            throw new ItemFailedException(path, TextKey.FailLocalNoSpace, null);
        try
        {
            using var output = new DownloadStage(stage, path, parent, initial);
            var whole = await output.Fill(write);
            Check(Target(pair, path), selected, expected);
            if (StatxMetadata.Identity(parent) != initial) throw new ChangedUnderneathException(path);
            if (expected is { IsFolder: false }) await replacing();
            else if (expected != null && !await replacing()) throw new ItemFailedException(path, TextKey.FailKindDiffers, null);
            ct.ThrowIfCancellationRequested();
            (string Entry, string Path)? kept = null;
            if (expected is { IsFolder: false }) { kept = await Bin.KeepAsync(pair, path, expected, ct, selected, newHash, reading); appLog.Result(nameof(Recycle), nameof(Outcome.Done), path, pair.Id); }
            Check(pair, selected, null);
            output.Check();
            output.Publish(target);
            var placed = new LocalFacts(false, whole.Inode, whole.Size, LocalInventory.MtimeTicks(whole.Modified, whole.ModifiedNs));
            return Target(pair, selected, exact: true).Facts == placed
                ? (placed, kept?.Entry) : throw new ChangedUnderneathException(path);
        }
        catch (Exception e) when (FullVolume(e)) { throw new InsufficientSpaceException(e); }
    }

    bool ILocalFiles.RootExists(string path) => Core.Act.LocalFileReads.RootExists(path);

    /// <inheritdoc/>
    public (long Volume, string FileId, DriveType? Type) RootIdentity(string path)
    {
        var (volume, file) = LocalInventory.RootIdentity(path);
        return (volume, file, null);
    }

    /// <inheritdoc/>
    public Func<IEnumerable<string>, IReadOnlySet<string>?, CancellationToken, Task<IReadOnlySet<string>>> EmptyBin => (_, listed, ct) => Bin.ClearAsync(null, listed, ct);
    /// <inheritdoc/>
    public Task<long> BinSizeAsync(IEnumerable<string> pairRoots, CancellationToken ct) => Bin.SizeAsync(ct);

    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct) => Bin.TrimAsync(clock, days, ct);
    // The host has drained this pair's transfers; Android cannot check other apps' open handles.
    bool ILocalFiles.MayMoveStage(PairDef pair, string path) => true;
}
