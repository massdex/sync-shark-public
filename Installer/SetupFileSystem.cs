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

/// <summary>Owns native no-follow identities and exact installer file and mount-point effects.</summary>
// Windows PowerShell setup cannot load the application's .NET runtime.
public sealed class SetupFileSystem : IDisposable
{
    private const uint ReadAttributes = 0x80;
    private const uint DeleteAccess = 0x10000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int MountPointPathOffset = 16; // REPARSE_DATA_BUFFER.MountPointReparseBuffer.PathBuffer
    private const uint MountPointTag = 0xA0000003;
    private const uint GetReparsePoint = 0x000900A8;
    private const int MaximumReparseBytes = 16 * 1024; // MAXIMUM_REPARSE_DATA_BUFFER_SIZE, Windows SDK.
    // FILE_INFO_BY_HANDLE_CLASS and FILE_ATTRIBUTE_* values, Windows SDK (minwinbase.h, winnt.h).
    private const int FileRenameInfo = 3;
    private const int FileDispositionInfo = 4;
    private const int FileStreamInfo = 7;
    private const string DefaultStream = "::$DATA";
    private const uint DirectoryAttribute = 0x10;
    private const uint ReparsePointAttribute = 0x400;
    private const uint OfflineAttribute = 0x1000;
    private readonly SafeFileHandle handle;
    private readonly bool isDirectory;
    private readonly bool junction;
    /// <summary>The full path the handle was opened at, updated by Rename.</summary>
    public string Path { get; private set; }
    /// <summary>Volume serial and file index of the held object, stable across renames.</summary>
    public string Identity { get; private set; }

    private SetupFileSystem(string path, bool isDirectory, bool writable, bool junction, bool mutable = false, bool claim = false, FileStream created = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        this.isDirectory = isDirectory;
        this.junction = junction;
        uint access = ReadAttributes | GenericRead;
        if (mutable || junction || writable) access |= DeleteAccess;
        if (writable) access |= GenericWrite;
        // Windows opens a cross-directory rename target for write; never share delete.
        uint share = isDirectory && !junction ? 3U : 1U;
        handle = created == null
            ? CreateFile(Path, access, claim ? 0U : share, IntPtr.Zero, claim ? 4U : 3U, OpenReparsePoint | BackupSemantics, IntPtr.Zero)
            : ReOpenFile(created.SafeFileHandle, access, (uint)(FileShare.Read | FileShare.Write), OpenReparsePoint);
        if (handle.IsInvalid) { var error = new Win32Exception(); handle.Dispose(); throw error; }
        try
        {
            Identity = IdentityOf(handle, Path, isDirectory, junction);
            if (junction) ReadJunction();
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>Opens a directory read-only without following reparse points; sharing blocks its deletion while held.</summary>
    public static SetupFileSystem OpenDirectory(string path) { return new SetupFileSystem(path, true, false, false); }

    /// <summary>Holds every directory from the volume root down to path, outermost first, optionally creating missing ones.</summary>
    public static List<SetupFileSystem> OpenAncestry(string path, bool create)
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
                held.Add(OpenDirectory(folder));
            }
            return held;
        }
        catch { foreach (var item in held) item.Dispose(); throw; }
    }
    /// <summary>Opens a directory with delete access so Delete can remove it once empty.</summary>
    public static SetupFileSystem OpenMutableDirectory(string path) { return new SetupFileSystem(path, true, false, false, true); }
    /// <summary>Opens a single-link ordinary file read-only without following reparse points.</summary>
    public static SetupFileSystem OpenFile(string path) { return new SetupFileSystem(path, false, false, false); }
    /// <summary>Opens a single-link ordinary file with delete access so Delete or Rename can act on exactly this file.</summary>
    public static SetupFileSystem OpenMutableFile(string path) { return new SetupFileSystem(path, false, false, false, true); }
    // A read-only hold on the created object lets ordinary readers open it after the writer closes.
    internal static SetupFileSystem HoldResource(FileStream created) { return new SetupFileSystem(created.Name, false, false, false, created: created); }

    internal FileStream OpenResourceWriter()
    {
        var writer = ReOpenFile(handle, GenericWrite, (uint)FileShare.Read, OpenReparsePoint);
        if (writer.IsInvalid) { var error = new Win32Exception(); writer.Dispose(); throw error; }
        try { Verify(); return new FileStream(writer, FileAccess.Write); }
        catch { writer.Dispose(); throw; }
    }

    /// <summary>Creates or opens the file with no sharing; the handle is the exclusive claim while held.</summary>
    public static SetupFileSystem OpenClaim(string path) { return new SetupFileSystem(path, false, true, false, false, true); }
    /// <summary>Opens a mount-point junction itself, not its target, with write and delete access.</summary>
    public static SetupFileSystem OpenJunction(string path) { return new SetupFileSystem(path, true, true, true); }

    /// <summary>True when any object exists at path; reads attributes only and follows nothing.</summary>
    public static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>Returns the normalized NT path of the held object, resolving ancestor junctions.</summary>
    public string GetFinalPath()
    {
        const uint volumeNameNt = 2; // FILE_NAME_NORMALIZED | VOLUME_NAME_NT
        const int queryLengthOnly = 0;
        int capacity = checked((int)GetFinalPathNameByHandle(handle, null, queryLengthOnly, volumeNameNt));
        if (capacity == 0) throw new Win32Exception();
        var file = new StringBuilder(capacity);
        if (GetFinalPathNameByHandle(handle, file, capacity, volumeNameNt) != capacity - 1) throw new Win32Exception();
        return file.ToString();
    }

    /// <summary>True when the process was started from exactly the held file.</summary>
    public bool IsProcessImage(SafeProcessHandle process)
    {
        string file = GetFinalPath();
        int capacity = file.Length + 1;
        var image = new StringBuilder(capacity);
        if (QueryFullProcessImageName(process, 1, image, ref capacity))
            return String.Equals(file, image.ToString(), StringComparison.OrdinalIgnoreCase);
        if (Marshal.GetLastWin32Error() == 122) return false; // A longer image path cannot match.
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
        using (var hash = SHA256.Create())
        {
            stream.Position = 0;
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }
    }

    /// <summary>The held junction's raw mount-point reparse data.</summary>
    public byte[] ReadJunction()
    {
        byte[] buffer = new byte[MaximumReparseBytes];
        uint count;
        if (!DeviceIoControl(handle, GetReparsePoint, null, 0, buffer, buffer.Length, out count, IntPtr.Zero))
            throw new Win32Exception();
        if (count < MountPointPathOffset || BitConverter.ToUInt32(buffer, 0) != MountPointTag ||
            BitConverter.ToUInt16(buffer, 4) + 8 != count) throw new InvalidDataException();
        Array.Resize(ref buffer, (int)count);
        return buffer;
    }

    /// <summary>The full path the held junction points to.</summary>
    public string JunctionTarget()
    {
        byte[] data = ReadJunction();
        int offset = BitConverter.ToUInt16(data, 8), length = BitConverter.ToUInt16(data, 10);
        if (MountPointPathOffset + offset + length > data.Length || length % 2 != 0) throw new InvalidDataException();
        string target = Encoding.Unicode.GetString(data, MountPointPathOffset + offset, length);
        if (!target.StartsWith(@"\??\", StringComparison.Ordinal)) throw new InvalidDataException();
        return System.IO.Path.GetFullPath(target.Substring(4));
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
    public void Verify() { Information(handle, Path, isDirectory, junction); }

    // Borrow the exclusive writer's handle; the name alone cannot prove which file it created.
    internal static string IdentityOf(SafeFileHandle handle, string path, bool isDirectory = false, bool junction = false)
    {
        FileInformation info = Information(handle, path, isDirectory, junction);
        return info.Volume.ToString("X8") + ":" + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8");
    }

    private static FileInformation Information(SafeFileHandle handle, string path, bool isDirectory, bool junction)
    {
        FileInformation result;
        if (!GetFileInformationByHandle(handle, out result)) throw new Win32Exception();
        if (((result.Attributes & DirectoryAttribute) != 0) != isDirectory ||
            ((result.Attributes & ReparsePointAttribute) != 0) != junction ||
            (!isDirectory && result.Links != 1) || (result.Attributes & OfflineAttribute) != 0)
            throw new InvalidDataException(Massdex.SyncShark.SetupMessages.Text("object.invalid", path));
        return result;
    }

    /// <summary>Gives the detached process a non-inheritable hold until its own exit.</summary>
    public void HoldThrough(SafeProcessHandle process)
    {
        IntPtr copy;
        if (!DuplicateHandle(new IntPtr(-1), handle, process, out copy, 0, false, 2)) throw new Win32Exception();
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr source, SafeFileHandle file, SafeProcessHandle target, out IntPtr copy, uint access, bool inherit, uint options);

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
    private static extern SafeFileHandle ReOpenFile(SafeFileHandle file, uint access, uint share, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, IntPtr information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputLength, byte[] output, int outputLength, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);
}
