using System.ComponentModel;
using System.Security.AccessControl;
using static SyncShark.Core.LocalFeed.LocalErrors;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;

namespace SyncShark.Core.LocalFeed;
/// <summary>Enumerates native directory metadata and shares classification with exact-name reads.</summary>
public static class LocalWalk
{
    private sealed record DirectoryEntryInfo(string Name,long FileId,long Size,long LastWriteFileTime,FileAttributes Attributes,uint ReparseTag);
    private const int FileIdBothDirectoryInfo = 10;
    private const int FileIdBothDirectoryInformation = 37;
    private const int ErrorNoMoreFiles = 18; // winerror.h ERROR_NO_MORE_FILES
    private const string NativeLibrary = "ntdll.dll";
    private const uint FileOpenForBackupIntent = 0x00004000; // wdm.h FILE_OPEN_FOR_BACKUP_INTENT: the native form of FILE_FLAG_BACKUP_SEMANTICS for one leaf open
    // FILE_ID_BOTH_DIR_INFO offsets (Windows SDK default packing; identical on x86/x64/ARM64):
    // NextEntryOffset 0, LastWriteTime 24, EndOfFile 40, FileAttributes 56, FileNameLength 60, EaSize 64,
    // ShortNameLength 68, ShortName[12] 70, FileId 96, FileName 104. For a reparse point the file system reports the
    // reparse tag in EaSize (the same value FindFirstFile returns in dwReserved0), so the listing derives the tag without
    // opening the leaf; a held reparse object is classified separately on its opened handle.
    private const int NextEntryOffsetOffset = 0;
    private const int LastWriteTimeOffset = 24;
    private const int EndOfFileOffset = 40;
    private const int FileAttributesOffset = 56;
    private const int FileNameLengthOffset = 60;
    private const int EaSizeOffset = 64;
    private const int FileIdOffset = 96;
    private const int FileNameOffset = 104;
    // NTFS maximum name length, 255 UTF-16 units.
    internal const int MaxNameCharacters = 255;
    private const int NamedBufferSize = FileNameOffset + MaxNameCharacters * sizeof(char);

    internal static DirectoryIdentity Expected(RootIds ids)
    {
        var bits = ids.LocalRootFileId.Split(':');
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (bits.Length is < 1 or > 2 || !ulong.TryParse(bits[^1], System.Globalization.NumberStyles.None, culture, out var low)) throw new InvalidDataException(Text.Get(TextKey.RootLocalIdentityUnavailable));
        return new(unchecked((ulong)ids.VolumeSerial), low, bits.Length == 1 ? null : ulong.Parse(bits[0], culture));
    }

    internal static LocalSeen? ReadRangeRoot(string root, RootIds expected, string range)
    {
        var names = PathNames.NormalizeRelative(range).Split('/');
        var dir = DriveIdentity.Open(root, list: true, expectedRoot: Expected(expected));
        try
        {
            var path = string.Empty;
            for (var i = 0; ; i++)
            {
                var row = Named(dir, names[i]);
                if (row == null) return null;
                path = PathNames.Child(path, row.Name);
                if (i == names.Length - 1) return new(path, LocalStat.Read(Path.Combine(root, path)));
                if (!row.Attributes.HasFlag(FileAttributes.Directory)) return null;
                var child = OpenListed(dir, row.Name, row.FileId, path, out _, out var skip, out _);
                if (skip is not null) { child.Dispose(); throw new ChangedUnderneathException(path); }
                dir.Dispose(); dir = child;
            }
        }
        finally { dir.Dispose(); }
    }

    /// <summary>Walks the physical tree without rules. Blocking names prevent materialization from completing.</summary>
    public static async IAsyncEnumerable<(IReadOnlyList<LocalSeen> Seen, IReadOnlyList<(string Key, bool IsFolder)> Blocking)> WalkAsync(
        string pcRoot, RootIds expected, string? startFolder, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var batch in WalkAsync(pcRoot, expected, null, startFolder, ct)) yield return (batch.Seen, batch.Unread);
    }

    // One directory enumerator yields bounded batches while retaining its native handle and unread entries.
    public static async IAsyncEnumerable<WalkBatch> WalkAsync(string pcRoot, RootIds expected, PathScope? scope, string? underKey, [EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        using var root = DriveIdentity.Open(pcRoot, list: true, expectedRoot: Expected(expected));
        var held = new Stack<SafeFileHandle>();
        var frames = new Stack<(string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows)>();
        var seen = new List<LocalSeen>(); var unread = new List<(string,bool)>(); var skipped = new List<(string,bool)>();
        var limit = SettingsParser.Load().StoreBatchRows;
        try
        {
            var dir = root; var path = string.Empty;
            DirectoryEntryInfo? start = null;
            if (!string.IsNullOrEmpty(underKey))
            {
                var parts = PathNames.NormalizeRelative(underKey).Split('/');
                for (var i = 0; i < parts.Length; i++)
                {
                    DirectoryEntryInfo? row = null; bool unreadParent = false;
                    try { row = Named(dir,parts[i]); }
                    catch (Exception e) when (scope is null && LocalErrors.IsFileFailure(e)) { unreadParent = true; }
                    if (unreadParent) { yield return new([],[(path,true)],[]); yield break; }
                    if (row is null && scope is null) yield break;
                    if (row is null) throw new ChangedUnderneathException(underKey);
                    if (scope is null && i == parts.Length-1) { start = row; break; }
                    path = PathNames.Child(path, row.Name);
                    if (scope?.Excludes(path, null, true) == true) yield break;
                    if (scope is null && (!row.Attributes.HasFlag(FileAttributes.Directory) || KnownSpecial(row))) yield break;
                    TextKey? skip; bool blocks;
                    try { dir = OpenListed(dir,row.Name,row.FileId,path,out _,out skip,out blocks); held.Push(dir); }
                    catch (Exception e) when (scope is null && (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException))
                    { skip = TextKey.SkipUnreadable; blocks = true; }
                    if (skip is not null)
                    {
                        if (scope is not null) throw new ChangedUnderneathException(path);
                        if (blocks) yield return new([],[(path,true)],[]);
                        yield break;
                    }
                }
            }
            var entries = start is null ? Enumerate(dir,path.Length == 0 && scope is not null ? pcRoot : null) : new[] {start};
            frames.Push((path,dir,entries.GetEnumerator()));
            while (frames.TryPeek(out var frame))
            {
                ct.ThrowIfCancellationRequested();
                if (!Advance(frame.Rows, out var failure))
                {
                    frames.Pop().Rows.Dispose();
                    if (frame.Handle != root) held.Pop().Dispose();
                    if (failure is not null)
                    {
                        if (frame.Path == path && scope is not null) throw new InventoryIncompleteException(failure.Message,failure);
                        unread.Add((frame.Path,true));
                    }
                }
                else
                {
                    var row = frame.Rows.Current; var child = PathNames.Child(frame.Path,row.Name);
                    var folder = row.Attributes.HasFlag(FileAttributes.Directory);
                    if ((!folder && StageNames.IsStage(row.Name)) || scope?.Excludes(child,null,folder) == true) continue;
                    if (KnownSpecial(row))
                        skipped.Add((child,folder)); // The listed tag proves this is not a provider placeholder; never follow it.
                    else try
                    {
                        var handle = OpenListed(frame.Handle,row.Name,row.FileId,child,out var basic,out var skip,out var blocks,folder);
                        if (skip is not null)
                        {
                            handle.Dispose();
                            (scope is null && blocks ? unread : skipped).Add((child,folder));
                        }
                        else
                        {
                            if (folder) { held.Push(handle); frames.Push((child,handle,Enumerate(handle,null).GetEnumerator())); }
                            else handle.Dispose();
                            var time = ((long)basic.LastWriteTime.dwHighDateTime << 32) | (uint)basic.LastWriteTime.dwLowDateTime;
                            seen.Add(new(child,new(folder,row.FileId,folder ? 0 : ((long)basic.FileSizeHigh << 32) | basic.FileSizeLow,folder ? 0 : DateTime.FromFileTimeUtc(time).Ticks,basic.FileAttributes)));
                        }
                    }
                    catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { unread.Add((child,folder)); }
                }
                if (seen.Count+unread.Count+skipped.Count >= limit) { yield return new(seen,unread,skipped); seen=[]; unread=[]; skipped=[]; }
            }
            if (seen.Count+unread.Count+skipped.Count != 0) yield return new(seen,unread,skipped);
        }
        finally { while (frames.TryPop(out var frame)) frame.Rows.Dispose(); while (held.TryPop(out var handle)) handle.Dispose(); }
    }
    private static bool KnownSpecial(DirectoryEntryInfo row) => row.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
        row.ReparseTag != 0 && !Placeholders.IsCloudFilesReparseTag(row.ReparseTag);
    // One direct child of the still-held directory. Opening a substitute by name never authenticates it.
    private static SafeFileHandle OpenListed(SafeFileHandle parent, string name, long listedId, string path,
        out DriveIdentity.ByHandleFileInformation basic, out TextKey? skip, out bool blocks, bool folder = true)
    {
        var unicode = new UnicodeString { Buffer = name, Length = checked((ushort)(name.Length * sizeof(char))), MaximumLength = checked((ushort)((name.Length + 1) * sizeof(char))) };
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            Marshal.StructureToPtr(unicode, buffer, false);
            var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), Root = parent.DangerousGetHandle(), Name = buffer, Flags = 0x40 }; // OBJ_CASE_INSENSITIVE
            // FILE_DIRECTORY_FILE restricts the allowed open options; require directory kind on the held handle below instead. A file adds
            // FILE_OPEN_FOR_BACKUP_INTENT, the native form of the FILE_FLAG_BACKUP_SEMANTICS every other leaf open here uses (DriveIdentity.Open, LocalNative.Open).
            var openOptions = 0x00400000u | 0x00200000 | 0x20 | (folder ? 0u : FileOpenForBackupIntent); // FILE_OPEN_NO_RECALL | FILE_OPEN_REPARSE_POINT | FILE_SYNCHRONOUS_IO_NONALERT [| FILE_OPEN_FOR_BACKUP_INTENT]
            var status = NtOpenFile(out var child, (uint)(FileSystemRights.Synchronize | FileSystemRights.ReadAttributes | (folder ? FileSystemRights.ListDirectory : (FileSystemRights)0)), ref attributes, out _, folder ? FileShare.ReadWrite : FileShare.ReadWrite | FileShare.Delete, openOptions);
            GC.KeepAlive(parent);
            try
            {
                if (status < 0)
                {
                    var error = (int)RtlNtStatusToDosError(status);
                    if (Missing(error)) throw new ChangedUnderneathException(path);
                    throw new Win32Exception(error);
                }
                basic = DriveIdentity.Basic(child);
                if (unchecked((long)(((ulong)basic.FileIndexHigh << 32) | basic.FileIndexLow)) != listedId ||
                    basic.FileAttributes.HasFlag(FileAttributes.Directory) != folder) throw new ChangedUnderneathException(path);
                skip = LocalNative.Classify(child,basic.FileAttributes,out blocks);
                return child;
            }
            catch { child.Dispose(); throw; }
        }
        finally { Marshal.DestroyStructure<UnicodeString>(buffer); Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
    {
        public int Length;
        public IntPtr Root, Name;
        public uint Flags;
        public IntPtr SecurityDescriptor, SecurityQos;
    }
    [DllImport(NativeLibrary)] private static extern int NtOpenFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes, out IoStatusBlock io, FileShare share, uint options);

    private static bool Advance(IEnumerator<DirectoryEntryInfo> children, out Exception? failure)
    {
        failure = null;
        try { return children.MoveNext(); }
        catch (Exception e) when (LocalErrors.IsFileFailure(e)) { failure = e; return false; }
    }
    private static IEnumerable<DirectoryEntryInfo> Enumerate(SafeFileHandle handle, string? configuredRoot)
    {
        // .NET FileSystemEnumerator.StandardBufferSize; EnumerationOptions.BufferSize: "Typical is 4K".
        const int bufferSize = 4096;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            while (true)
            {
                if (!GetFileInformationByHandleEx(handle, FileIdBothDirectoryInfo, buffer, (uint)bufferSize))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorNoMoreFiles) yield break;
                    var failure = new Win32Exception(error);
                    if (configuredRoot is not null) throw new ChangedUnderneathException(configuredRoot, failure);
                    throw failure;
                }
                var offset = 0;
                while (true)
                {
                    var nextOffset = Marshal.ReadInt32(buffer, offset + NextEntryOffsetOffset);
                    var item = Decode(buffer + offset);
                    if (item is not null) yield return item;
                    if (nextOffset == 0) break;
                    offset += nextOffset;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Looks up one name without opening the child; returns null if no matching entry exists,
    /// including when the opened parent is proven to be an ordinary file.</summary>
    private static DirectoryEntryInfo? Named(SafeFileHandle handle, string name, string? configuredRoot = null)
    {
        if (name.Length == 0 || name.Length > MaxNameCharacters) return null;
        var filter = new UnicodeString
        {
            Length = checked((ushort)(name.Length * sizeof(char))),
            MaximumLength = checked((ushort)((name.Length + 1) * sizeof(char))),
            Buffer = name
        };
        var buffer = Marshal.AllocHGlobal(NamedBufferSize);
        try
        {
            // shortcut: case-sensitive directories can reject differently cased names; extend when these roots are supported.
            var status = NtQueryDirectoryFile(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _,
                buffer, NamedBufferSize, FileIdBothDirectoryInformation, true, ref filter, true);
            if (status < 0)
            {
                var error = (int)RtlNtStatusToDosError(status);
                if (error is ErrorFileNotFound or ErrorNoMoreFiles) return null;
                if (configuredRoot is not null) throw new ChangedUnderneathException(configuredRoot, new Win32Exception(error));
                // A replaced parent proves absence only on this handle, never by reopening its path.
                if (error == ErrorInvalidParameter &&
                    (DriveIdentity.Basic(handle).FileAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                    return null;
                throw new Win32Exception(error);
            }
            var item = Decode(buffer);
            // Reject DOS aliases; callers match the long name, as the listing does.
            // shortcut: volume upcase tables can disagree with OrdinalIgnoreCase; reconcile when supporting those casing rules.
            return item is not null && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase) ? item : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static DirectoryEntryInfo? Decode(IntPtr record)
    {
        var nameLength = Marshal.ReadInt32(record, FileNameLengthOffset);
        if (nameLength <= 0 || nameLength > MaxNameCharacters * sizeof(char) || nameLength % sizeof(char) != 0) throw new IOException();
        var name = Marshal.PtrToStringUni(record + FileNameOffset, nameLength / sizeof(char));
        if (name is null or "." or "..") return null;
        var attributes = (FileAttributes)(uint)Marshal.ReadInt32(record, FileAttributesOffset);
        return new DirectoryEntryInfo(name, Marshal.ReadInt64(record, FileIdOffset),
            Marshal.ReadInt64(record, EndOfFileOffset),
            Marshal.ReadInt64(record, LastWriteTimeOffset), attributes,
            (attributes & FileAttributes.ReparsePoint) != 0 ? (uint)Marshal.ReadInt32(record, EaSizeOffset) : 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        [MarshalAs(UnmanagedType.LPWStr)] public string Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [DllImport(NativeLibrary)]
    private static extern int NtQueryDirectoryFile(SafeFileHandle fileHandle, IntPtr @event, IntPtr apcRoutine,
        IntPtr apcContext, out IoStatusBlock ioStatusBlock, IntPtr fileInformation, uint length,
        int fileInformationClass, [MarshalAs(UnmanagedType.U1)] bool returnSingleEntry,
        ref UnicodeString fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);

    [DllImport(NativeLibrary)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass,
        IntPtr lpFileInformation, uint dwBufferSize);

}
