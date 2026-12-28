using System.ComponentModel;
using System.Security.AccessControl;
using static SyncShark.Core.Contracts.LocalErrors;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;

namespace SyncShark.Core.LocalFeed;
/// <summary>Enumerates native directory metadata and shares classification with exact-name reads.</summary>
// Full walks and range reads share the same handle-relative directory lookup so neither follows a replaced child.
public static partial class LocalWalk
{
    private sealed record DirectoryEntryInfo(string Name,long FileId,FileAttributes Attributes,uint ReparseTag);
    private const int FileIdBothDirectoryInfo = 10;
    private const int FileIdBothDirectoryInformation = 37;
    private const int ErrorNoMoreFiles = 18; // winerror.h ERROR_NO_MORE_FILES
    private const string NativeLibrary = "ntdll.dll";
    private const uint ObjCaseInsensitive = 0x00000040; // ntdef.h OBJ_CASE_INSENSITIVE
    // wdm.h FILE_OPEN_NO_RECALL, FILE_OPEN_REPARSE_POINT, FILE_SYNCHRONOUS_IO_NONALERT.
    private const uint FileOpenNoRecall = 0x00400000, FileOpenReparsePoint = 0x00200000, FileSynchronousIoNonalert = 0x00000020;
    private const uint FileOpenForBackupIntent = 0x00004000; // wdm.h FILE_OPEN_FOR_BACKUP_INTENT: the native form of FILE_FLAG_BACKUP_SEMANTICS for one leaf open
    // FILE_ID_BOTH_DIR_INFO offsets (Windows SDK default packing; identical on x86/x64/ARM64):
    // NextEntryOffset 0, LastWriteTime 24, EndOfFile 40, FileAttributes 56, FileNameLength 60, EaSize 64,
    // ShortNameLength 68, ShortName[12] 70, FileId 96, FileName 104. For a reparse point the file system reports the
    // reparse tag in EaSize (the same value FindFirstFile returns in dwReserved0), so the listing derives the tag without
    // opening the leaf; a held reparse object is classified separately on its opened handle.
    private const int NextEntryOffsetOffset = 0;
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

    internal static LocalSeen? ReadRangeRoot(string root, RootIds expected, string range,bool nominate,PathScope scope,Action<string,long,bool>? reconcile)
    {
        using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.ReadLocal,range);
        var names = PathNames.Composed(range).Split('/');
        var dir = DriveIdentity.Open(root, list: true, expectedRoot: Expected(expected));
        try
        {
            var path = string.Empty;
            for (var i = 0; ; i++)
            {
                // Nothing on the PC can be reached under such a name. A reserved name or a final dot or space can be there and is looked up.
                if (WindowsNames.RefusedCharacter(names[i]) != null || names[i].Length > MaxNameCharacters) return new(range, null);
                var row = Named(dir, names[i]);
                if (row == null && PathNames.Alternate(names[i], LocalStat.CheckAlternate) is { } other)
                {
                    // NtQueryDirectoryFile captures its first search filter on the file object.
                    using var search = DriveIdentity.Open(Path.Combine(root, path), list: true);
                    if (DriveIdentity.FromHandle(search) != DriveIdentity.FromHandle(dir)) throw new ChangedUnderneathException(path);
                    row = Named(search, other);
                }
                if (row == null) return new(range, null);
                path = PathNames.Child(path, row.Name);
                var (hidden, excluded) = LeftOut(scope,path,row.Attributes.HasFlag(FileAttributes.Directory));
                MatchPin(scope,path,row.Attributes,row.FileId,excluded,reconcile);
                if (hidden) return null;
                if (i == names.Length - 1) return ReadLeaf(dir, row, path, nominate);
                if (!row.Attributes.HasFlag(FileAttributes.Directory)) return KnownSpecial(row) ? null : new(range, null);
                Descend(ref dir, row, path);
            }
        }
        finally { dir.Dispose(); }
    }

    /// <summary>Where in the pair the item with this number is now; null when it is gone or outside the pair.</summary>
    internal static string? PlaceOf(PairDef pair, long fileId, CancellationToken ct) =>
        IdentityPaths.NamesById(pair.LocalRoot, Expected(pair.Roots ?? throw new ItemFailedException(pair.LocalRoot, TextKey.FailRootUnbound, null)), unchecked((ulong)fileId), false, ct) is [var full]
            ? IdentityPaths.PlaceInPair(pair, full) : null;

    /// <summary>Opens this file for its attributes when its folder lists it as online-only and the caller then wants it. Null: it was left unopened.</summary>
    internal static SafeFileHandle? OpenOnlineOnly(string root, RootIds expected, string path, long fileId, Func<bool> wanted)
    {
        var names = path.Split('/');
        var dir = DriveIdentity.Open(root, list: true, expectedRoot: Expected(expected));
        try
        {
            for (var i = 0; ; i++)
            {
                var last = i == names.Length - 1;
                // A file in place of a folder is not opened: opening it to be listed would download it.
                if (Named(dir, names[i]) is not {} row || row.Attributes.HasFlag(FileAttributes.Directory) == last || last && row.FileId != fileId) throw new ChangedUnderneathException(path);
                if (last) return LocalFacts.IsOnlineOnlyAttributes(row.Attributes) && wanted() ? OpenListed(dir, row.Name, row.FileId, path, out _, out _, out _, out _, folder: false) : null;
                Descend(ref dir, row, path);
            }
        }
        finally { dir.Dispose(); }
    }

    private static void Descend(ref SafeFileHandle dir, DirectoryEntryInfo row, string path)
    {
        var child = OpenListed(dir, row.Name, row.FileId, path, out _, out var skip, out _, out _);
        if (skip is not null) { child.Dispose(); throw new ChangedUnderneathException(path); }
        dir.Dispose();
        dir = child;
    }

    private static LocalSeen ReadLeaf(SafeFileHandle dir, DirectoryEntryInfo row, string path, bool nominate)
    {
        var folder = row.Attributes.HasFlag(FileAttributes.Directory);
        try
        {
            if (KnownSpecial(row)) return new(path, LocalFacts.Unread(folder, Placeholders.Skip(row.Attributes, row.ReparseTag), row.FileId));
            using var leaf = OpenListed(dir, row.Name, row.FileId, path, out var basic, out var skip, out _, out var needsMark, folder, nominate);
            return skip is null ? Observed(path, row, basic, folder, needsMark, nominate) : new(path, LocalFacts.Unread(folder, skip, row.FileId));
        }
        catch (Exception e) when (e is ChangedUnderneathException || LocalErrors.IsFileFailure(e) && !InsufficientSpaceException.IsDiskFull(e))
        {
            return new(path, LocalFacts.Unread(folder, listedId: row.FileId));
        }
    }

    /// <summary>Walks the physical tree without rules. Blocking names prevent materialization from completing.</summary>
    public static async IAsyncEnumerable<(IReadOnlyList<LocalSeen> Seen, IReadOnlyList<LocalSeen> Blocking)> WalkAsync(
        string pcRoot, RootIds expected, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var batch in WalkAsync(pcRoot, expected, null, null, ct)) yield return (batch.Seen, batch.Unread);
    }

    /// <summary>Walks the pair root and yields batches of the items it saw and the entries it could not read.</summary>
    // Keep traversal and batch yields in the same iterator so cancellation or early exit releases every ancestor handle.
    public static async IAsyncEnumerable<WalkBatch> WalkAsync(string pcRoot, RootIds expected, PathScope? scope, LocalSeen? selected, [EnumeratorCancellation] CancellationToken ct, bool nominate = false, Action<string,long,bool>? reconcile = null, EngineSettings? settings = null)
    {
        ct.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        if (selected is { Facts: not { IsFolder: true, Size: >= 0 } }) yield break;
        using var root = DriveIdentity.Open(pcRoot, list: true, expectedRoot: Expected(expected));
        var held = new Stack<SafeFileHandle>();
        var frames = new Stack<(string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows)>();
        var seen = new List<LocalSeen>(); var unread = new List<LocalSeen>();
        var limit = (settings ?? SettingsParser.Load()).StoreBatchRows;
        try
        {
            var path = Start(root,pcRoot,scope,selected,held,frames);
            while (frames.TryPeek(out var frame))
            {
                ct.ThrowIfCancellationRequested();
                if (!Advance(frame.Rows, frame.Path.Length==0?pcRoot:frame.Path, out var failure))
                {
                    frames.Pop().Rows.Dispose();
                    if (frame.Handle != root) held.Pop().Dispose();
                    if (failure is not null)
                    {
                        if (frame.Path == path && scope is not null) throw new InventoryIncompleteException(failure.Message,failure);
                        // The folder is still the current row of the folder above it.
                        unread.Add(new(frame.Path,LocalFacts.Unread(true,listedId:frames.TryPeek(out var above) ? above.Rows.Current.FileId : 0)));
                    }
                }
                else Visit(frame,scope,nominate,reconcile,held,frames,seen,unread);
                if (seen.Count+unread.Count >= limit) { yield return new(seen,unread); seen=[]; unread=[]; }
            }
            if (seen.Count+unread.Count != 0) yield return new(seen,unread);
        }
        finally { while (frames.TryPop(out var frame)) frame.Rows.Dispose(); while (held.TryPop(out var handle)) handle.Dispose(); }
    }
    private static bool KnownSpecial(DirectoryEntryInfo row) => row.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
        row.ReparseTag != 0 && !Placeholders.IsCloudFilesReparseTag(row.ReparseTag);
    // One direct child of the still-held directory. Opening a substitute by name never authenticates it.
    private static SafeFileHandle OpenListed(SafeFileHandle parent, string name, long listedId, string path,
        out DriveIdentity.ByHandleFileInformation basic, out TextKey? skip, out bool blocks, out bool needsMark, bool folder = true, bool nominate = false)
    {
        var unicode = new UnicodeString(name);
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            Marshal.StructureToPtr(unicode, buffer, false);
            var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), Root = parent.DangerousGetHandle(), Name = buffer, Flags = ObjCaseInsensitive };
            // FILE_DIRECTORY_FILE restricts the allowed open options; require directory kind on the held handle below instead. A file adds
            // FILE_OPEN_FOR_BACKUP_INTENT, the native form of the FILE_FLAG_BACKUP_SEMANTICS every other leaf open here uses (DriveIdentity.Open, LocalNative.Open).
            var openOptions = FileOpenNoRecall | FileOpenReparsePoint | FileSynchronousIoNonalert | (folder ? 0u : FileOpenForBackupIntent);
            var status = NtOpenFile(out var child, (uint)(FileSystemRights.Synchronize | FileSystemRights.ReadAttributes | (folder ? FileSystemRights.ListDirectory : (FileSystemRights)0)), ref attributes, out _, FileShare.ReadWrite | FileShare.Delete, openOptions);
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
                skip = LocalNative.Classify(child,ref basic.FileAttributes,((long)basic.FileSizeHigh << 32) | basic.FileSizeLow,out blocks,out needsMark,nominate);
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

    private static bool Advance(IEnumerator<DirectoryEntryInfo> children,string folder, out Exception? failure)
    {
        using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.ReadLocal,folder);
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

    // Null is reserved for a real miss on this held directory, not an invalid name or a DOS alias.
    private static DirectoryEntryInfo? Named(SafeFileHandle handle, string name)
    {
        if (name.Length == 0 || name.Length > MaxNameCharacters) throw new ChangedUnderneathException(name);
        var filter = new UnicodeString(name);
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
                throw new Win32Exception(error);
            }
            var item = Decode(buffer);
            // Reject DOS aliases; callers match the long name, as the listing does.
            // shortcut: volume upcase tables can disagree with OrdinalIgnoreCase; reconcile when supporting those casing rules.
            return item is not null && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase) ? item : throw new ChangedUnderneathException(name);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static DirectoryEntryInfo? Decode(IntPtr record)
    {
        var nameLength = Marshal.ReadInt32(record, FileNameLengthOffset);
        if (nameLength <= 0 || nameLength > MaxNameCharacters * sizeof(char) || nameLength % sizeof(char) != 0) throw new IOException(Text.Get(TextKey.WindowsReplyInvalid,
            (TextArg.Operation, nameof(DirectoryEntryInfo)), (TextArg.Name, nameof(nameLength)), (TextArg.Value, nameLength.ToString())));
        var name = Marshal.PtrToStringUni(record + FileNameOffset, nameLength / sizeof(char));
        if (name is null or "." or "..") return null;
        var attributes = (FileAttributes)(uint)Marshal.ReadInt32(record, FileAttributesOffset);
        return new DirectoryEntryInfo(name, Marshal.ReadInt64(record, FileIdOffset), attributes,
            (attributes & FileAttributes.ReparsePoint) != 0 ? (uint)Marshal.ReadInt32(record, EaSizeOffset) : 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        [MarshalAs(UnmanagedType.LPWStr)] public string Buffer;
        public UnicodeString(string name)
        {
            Buffer = name;
            Length = checked((ushort)(name.Length * sizeof(char)));
            MaximumLength = checked((ushort)(Length + sizeof(char))); // ntdef.h UNICODE_STRING: allocated bytes include the terminating WCHAR.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IoStatusBlock
    {
        public IntPtr Status;
        public nuint Information;
    }

    [DllImport(NativeLibrary)]
    private static extern int NtQueryDirectoryFile(SafeFileHandle fileHandle, IntPtr @event, IntPtr apcRoutine,
        IntPtr apcContext, out IoStatusBlock ioStatusBlock, IntPtr fileInformation, uint length,
        int fileInformationClass, [MarshalAs(UnmanagedType.U1)] bool returnSingleEntry,
        ref UnicodeString fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);

    [DllImport(NativeLibrary)]
    internal static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass,
        IntPtr lpFileInformation, uint dwBufferSize);
}
