#if NET8_0_OR_GREATER
#pragma warning disable CS8625
#endif
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

/// <summary>Owns native no-follow identities and exact installer file effects.</summary>
// Windows PowerShell setup cannot load the application's .NET runtime.
public sealed class SetupFileSystem : IDisposable
{
    private const uint ReadAttributes = 0x80;
    private const uint DeleteAccess = 0x10000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    // FILE_INFO_BY_HANDLE_CLASS and FILE_ATTRIBUTE_* values, Windows SDK (minwinbase.h, winnt.h).
    private const int FileRenameInfo = 3;
    private const int FileDispositionInfo = 4;
    private const int FileStreamInfo = 7;
    private const string DefaultStream = "::$DATA";
    private const uint DirectoryAttribute = 0x10;
    private const uint ReparsePointAttribute = 0x400;
    private const uint OfflineAttribute = 0x1000;
    private const int NativeProcessName = 1; // PROCESS_NAME_NATIVE, winbase.h
    /// <summary>ERROR_ACCESS_DENIED, winerror.h: Rename refused a folder, usually because something below it is open.</summary>
    public const int AccessDenied = 5;
    /// <summary>ERROR_SHARING_VIOLATION, winerror.h: another program has the object open.</summary>
    public const int SharingViolation = 32;
    /// <summary>ERROR_DIR_NOT_EMPTY, winerror.h: Delete refused a folder that still has content.</summary>
    public const int DirectoryNotEmpty = 145;
    internal readonly SafeFileHandle handle;
    private readonly bool isDirectory;
    /// <summary>The full path the handle was opened at, updated by Rename.</summary>
    public string Path { get; private set; }
    /// <summary>Volume serial and file index of the held object, stable across renames.</summary>
    public string Identity { get; private set; }

    private SetupFileSystem(string path, bool isDirectory, bool writable, bool mutable = false, bool claim = false, bool pair = false)
    {
        Path = System.IO.Path.GetFullPath(path);
        this.isDirectory = isDirectory;
        uint access = ReadAttributes | GenericRead;
        if (mutable || writable) access |= DeleteAccess;
        if (writable) access |= GenericWrite;
        // FileShare and FileMode carry the FILE_SHARE_* (winnt.h) and creation values (fileapi.h) of Windows.
        // The core layout check compares these statements word for word.
        // Windows opens a cross-directory rename target for write; never share delete.
        FileShare share = claim ? FileShare.None : isDirectory ? FileShare.ReadWrite : FileShare.Read;
        handle = CreateFile(Path, access, (uint)share, IntPtr.Zero, (uint)(claim ? FileMode.OpenOrCreate : FileMode.Open), OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception();
            handle.Dispose();
            // winerror.h: file/path not found, invalid drive, device not ready. Never suppress a failed identity read.
            int code = error.NativeErrorCode;
            if (pair && (code == 2 || code == 3 || code == 15 || code == 21)) throw new DirectoryNotFoundException(path, error);
            throw error;
        }
        try
        {
            Identity = IdentityOf(handle, Path, isDirectory, pair);
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>Opens a directory read-only without following reparse points; sharing blocks its deletion while held.</summary>
    public static SetupFileSystem OpenDirectory(string path) { return new SetupFileSystem(path, true, false); }

    /// <summary>Holds directories outermost first. Only read-only pair inspection accepts non-redirecting reparse marks.</summary>
    public static List<SetupFileSystem> OpenAncestry(string path, bool create, bool pair = false)
    {
        var chain = new Stack<string>();
        for (var entry = new DirectoryInfo(System.IO.Path.GetFullPath(path)); entry != null; entry = entry.Parent) chain.Push(entry.FullName);
        var held = new List<SetupFileSystem>();
        try
        {
            while (chain.Count > 0)
            {
                string folder = chain.Pop();
                if (create && !Exists(folder)) Directory.CreateDirectory(folder);
                held.Add(new SetupFileSystem(folder, true, false, pair: pair));
            }
            return held;
        }
        catch { foreach (var item in held) item.Dispose(); throw; }
    }
    /// <summary>Opens a directory with delete access so Delete can remove it once empty.</summary>
    public static SetupFileSystem OpenMutableDirectory(string path) { return new SetupFileSystem(path, true, false, true); }
    /// <summary>Opens a single-link ordinary file read-only without following reparse points.</summary>
    public static SetupFileSystem OpenFile(string path) { return new SetupFileSystem(path, false, false); }
    /// <summary>Opens a single-link ordinary file with delete access so Delete or Rename can act on exactly this file.</summary>
    public static SetupFileSystem OpenMutableFile(string path) { return new SetupFileSystem(path, false, false, true); }

    /// <summary>Creates or opens the file with no sharing; the handle is the exclusive claim while held.</summary>
    public static SetupFileSystem OpenClaim(string path) { return new SetupFileSystem(path, false, true, false, true); }

    /// <summary>True when any object exists at path; reads attributes only and follows nothing.</summary>
    public static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>Returns the normalized NT path of the held object, resolving ancestor junctions.</summary>
    public string GetFinalPath() { return ReadPathBuffer().ToString(); }
    private StringBuilder ReadPathBuffer()
    {
        const uint volumeNameNt = 2; // FILE_NAME_NORMALIZED | VOLUME_NAME_NT
        const int queryLengthOnly = 0;
        int capacity = checked((int)GetFinalPathNameByHandle(handle, null, queryLengthOnly, volumeNameNt));
        if (capacity == 0) throw new Win32Exception();
        var file = new StringBuilder(capacity);
        if (GetFinalPathNameByHandle(handle, file, capacity, volumeNameNt) != capacity - 1) throw new Win32Exception();
        return file;
    }

    /// <summary>True when the process was started from exactly the held file.</summary>
    public bool IsProcessImage(SafeProcessHandle process)
    {
        const int insufficientBuffer = 122; // ERROR_INSUFFICIENT_BUFFER, winerror.h
        var image = ReadPathBuffer();
        string file = image.ToString();
        int capacity = image.Capacity; // The native size query includes the terminating NUL.
        if (QueryFullProcessImageName(process, NativeProcessName, image, ref capacity))
            return String.Equals(file, image.ToString(), StringComparison.OrdinalIgnoreCase);
        if (Marshal.GetLastWin32Error() == insufficientBuffer) return false; // A longer image path cannot match.
        throw new Win32Exception();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int size, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int size);

    /// <summary>SHA-256 of the held file's bytes, read through the same handle.</summary>
    public string Hash()
    {
        using (var borrowed = new SafeFileHandle(handle.DangerousGetHandle(), false))
        using (var stream = new FileStream(borrowed, FileAccess.Read))
        {
            stream.Position = 0;
            return Hash(stream);
        }
    }

    /// <summary>SHA-256 of the rest of the stream, in the spelling Hash uses.</summary>
    public static string Hash(Stream content)
    {
        using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(content)).Replace("-", "");
    }

    /// <summary>Moves the held object to target by handle (never replacing an existing object) and revalidates it.</summary>
    public void Rename(string target)
    {
        Verify();
        target = System.IO.Path.GetFullPath(target);
        byte[] name = Encoding.Unicode.GetBytes(target);
        int nameOffset = (int)Marshal.OffsetOf(typeof(RenameInfo), "FileName");
        int bufferSize = nameOffset + name.Length + sizeof(char);
        IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            Marshal.Copy(new byte[nameOffset], 0, buffer, nameOffset);
            Marshal.WriteInt32(buffer, (int)Marshal.OffsetOf(typeof(RenameInfo), "FileNameLength"), name.Length);
            Marshal.Copy(name, 0, IntPtr.Add(buffer, nameOffset), name.Length);
            // FILE_RENAME_INFO.FileName is NUL-terminated; FileNameLength excludes that WCHAR.
            Marshal.WriteInt16(buffer, nameOffset + name.Length, 0);
            if (!SetFileInformationByHandle(handle, FileRenameInfo, buffer, (uint)bufferSize)) throw new Win32Exception();
            Path = target;
            Verify();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Marks exactly the held object for deletion and releases it; a non-empty directory fails, never recursing.</summary>
    public void Delete() { MarkDeleted(true); Dispose(); }

    /// <summary>Deletes the held file only while IsEmpty holds, and returns whether it did; otherwise the file stays.</summary>
    // A pending delete refuses every new open of any of the file's streams (measured on NTFS); the held unnamed stream alone does not.
    public bool DeleteIfEmpty()
    {
        Verify(); // A pending delete reports no links, so the kind is checked first.
        MarkDeleted(true);
        bool empty = false;
        try { empty = StreamsEmpty(); }
        finally { if (!empty) MarkDeleted(false); }
        if (empty) Dispose();
        return empty;
    }

    private void MarkDeleted(bool delete)
    {
        IntPtr buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, delete ? 1 : 0);
            if (!SetFileInformationByHandle(handle, FileDispositionInfo, buffer, sizeof(int))) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>True when the held file has no bytes in its default stream and no named stream, even an empty one.</summary>
    public bool IsEmpty() { Verify(); return StreamsEmpty(); }

    private bool StreamsEmpty()
    {
        // Room for exactly one entry, the default stream: any other stream does not fit, and a list that cannot be read is not empty.
        int nameOffset = (int)Marshal.OffsetOf(typeof(StreamInfo), "StreamName");
        int size = nameOffset + DefaultStream.Length * sizeof(char);
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetFileInformationByHandleEx(handle, FileStreamInfo, buffer, (uint)size)) return false;
            StreamInfo entry = Marshal.PtrToStructure<StreamInfo>(buffer);
            return entry.NextEntryOffset == 0 && entry.StreamSize == 0 && entry.StreamNameLength == size - nameOffset &&
                Marshal.PtrToStringUni(IntPtr.Add(buffer, nameOffset), DefaultStream.Length) == DefaultStream;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Revalidates the original object kind through its held no-follow handle.</summary>
    public void Verify() { Information(handle, Path, isDirectory); }

    // Borrow the exclusive writer's handle; the name alone cannot prove which file it created.
    internal static string IdentityOf(SafeFileHandle handle, string path, bool isDirectory = false, bool pair = false)
    {
        FileInformation info = Information(handle, path, isDirectory, pair);
        return info.Volume.ToString("X8") + ":" + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8");
    }

    private static FileInformation Information(SafeFileHandle handle, string path, bool isDirectory, bool pair = false)
    {
        FileInformation result;
        if (!GetFileInformationByHandle(handle, out result)) throw new Win32Exception();
        // Pair directories are inspected, never deleted. A cloud marker does not redirect the path like a junction.
        if (pair && (result.Attributes & ReparsePointAttribute) != 0)
        {
            const int fileAttributeTagInfo = 9; // minwinbase.h: FILE_ATTRIBUTE_TAG_INFO is two DWORDs.
            const int nameSurrogate = 0x20000000; // winnt.h: IsReparseTagNameSurrogate
            const int size = sizeof(uint) + sizeof(uint);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetFileInformationByHandleEx(handle, fileAttributeTagInfo, buffer, size)) throw new Win32Exception();
                int tag = Marshal.ReadInt32(buffer, sizeof(uint));
                if (tag != 0 && (tag & nameSurrogate) == 0) result.Attributes &= ~(ReparsePointAttribute | OfflineAttribute);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        if (((result.Attributes & DirectoryAttribute) != 0) != isDirectory ||
            (result.Attributes & ReparsePointAttribute) != 0 ||
            (!isDirectory && result.Links != 1) || (result.Attributes & OfflineAttribute) != 0)
            throw new InvalidDataException(Massdex.SyncShark.SetupMessages.Text("object.invalid", path));
        return result;
    }

    /// <summary>Releases the handle and any claim it holds.</summary>
    public void Dispose() { handle.Dispose(); }

    // FILE_RENAME_INFO (winbase.h); FileName is the first WCHAR of the name that follows the header.
    [StructLayout(LayoutKind.Sequential)]
    private struct RenameInfo { public uint Flags; public IntPtr RootDirectory; public uint FileNameLength; public char FileName; }
    // FILE_STREAM_INFO (winbase.h); StreamName is the first WCHAR of the name that follows the header.
    [StructLayout(LayoutKind.Sequential)]
    private struct StreamInfo { public uint NextEntryOffset; public uint StreamNameLength; public long StreamSize; public long StreamAllocationSize; public char StreamName; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, IntPtr information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);
    /// <summary>dwmapi.h: attribute 20, DWMWA_USE_IMMERSIVE_DARK_MODE, takes a four-byte BOOL. A refusal is only returned.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
