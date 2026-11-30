using System.ComponentModel;
using static SyncShark.Core.LocalFeed.LocalErrors;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

/// <summary>Reads local root identities and resolves a full NTFS file identity to its current path without enumerating parents or hydrating content.</summary>
public sealed class IdentityPaths
{
    private const uint FileIdType = 0; // winbase.h FILE_ID_TYPE.FileIdType

    // The legacy handle reports the low 32 bits of FILE_ID_INFO's volume serial.
    private static bool SameVolume(uint legacySerial, ulong nativeSerial) => legacySerial == unchecked((uint)nativeSerial);

    // A retired id opens as file or path not found, or as ERROR_INVALID_PARAMETER on current Windows. 87 is observed,
    // not documented (the OpenFileById reference names no error for a missing id), and a malformed descriptor or
    // handle answers it too; with documentedAbsenceOnly it counts only after a control open of the root succeeds.
    private static bool Retired(SafeFileHandle volume, DirectoryIdentity root, int openError)
    {
        if (openError is ErrorFileNotFound or ErrorPathNotFound) return true;
        if (openError != ErrorInvalidParameter) return false;
        // B-179: the root's own id opening through the same handle and call proves the 87 is this id's answer.
        using var control = OpenById(volume, root.FileId);
        return !control.IsInvalid;
    }

    public static string? PathById(string rootPath, DirectoryIdentity expectedRoot, ulong fileId, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        ArgumentException.ThrowIfNullOrEmpty(rootPath);
        ArgumentNullException.ThrowIfNull(expectedRoot);
        cancellationToken.ThrowIfCancellationRequested();
        var fullRoot = Path.GetFullPath(rootPath);
        var volumeRoot = Path.GetPathRoot(fullRoot);
        if (volumeRoot is not [_, ':', ..])
            throw new ItemFailedException(rootPath, TextKey.RootLocalNetworkUnsupported, null);
        using var rootHandle = DriveIdentity.Open(rootPath, expectedRoot: expectedRoot);
        using var volume = OpenVolume(volumeRoot, rootPath, expectedRoot);
        using var handle = OpenById(volume, fileId);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (Retired(volume, expectedRoot, error)) return null;
            throw new Win32Exception(error);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return DriveIdentity.Basic(handle).NumberOfLinks == 0 ? null : FinalPath(handle);
    }

    // The volume is part of root authentication, not a failed lookup of a child ID.
    private static SafeFileHandle OpenVolume(string volumeRoot, string rootPath, DirectoryIdentity expectedRoot)
    {
        SafeFileHandle? volume = null;
        try
        {
            volume = DriveIdentity.Open(volumeRoot);
            if (!SameVolume(DriveIdentity.Basic(volume).VolumeSerialNumber, expectedRoot.VolumeSerialNumber))
                throw new ChangedUnderneathException(rootPath);
            return volume;
        }
        catch (Exception error) when (LocalErrors.IsFileFailure(error))
        {
            volume?.Dispose();
            throw new ChangedUnderneathException(rootPath, error);
        }
        catch { volume?.Dispose(); throw; }
    }

    private const int MaximumPathCharacters = 32768; // Win32 extended-length path limit 32,767 plus the terminator.

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[MaximumPathCharacters];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) throw new IOException(Text.Get(TextKey.RootLocalIdentityUnavailable));
        var value = new string(buffer, 0, (int)length);
        if (value.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) return "\\\\" + value[8..];
        return value.StartsWith("\\\\?\\", StringComparison.Ordinal) ? value[4..] : value;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle h,[Out] char[] chars,uint length,uint flags);

    /// <summary>Opens a file or directory by identity without following reparse points or hydrating content.
    /// The caller owns the returned handle and interprets the native error when it is invalid.</summary>
    private static SafeFileHandle OpenById(SafeFileHandle volume, ulong fileId)
    {
        var id = new FileIdDescriptor { Size = (uint)Marshal.SizeOf<FileIdDescriptor>(), Type = FileIdType, Id = fileId };
        return OpenFileByIdNative(volume, ref id, LocalNative.ReadAttributes,
            FileShare.Read | FileShare.Write | FileShare.Delete, IntPtr.Zero, LocalNative.BackupSemantics | LocalNative.NoRecallAndOpenReparsePoint);
    }

    // FILE_ID_DESCRIPTOR is 24 bytes (winbase.h: dwSize, Type, 16-byte union); the struct declares only the 8-byte id.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FileIdDescriptor
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public ulong Id;
    }

    [DllImport("kernel32.dll", EntryPoint = "OpenFileById", SetLastError = true)]
    private static extern SafeFileHandle OpenFileByIdNative(SafeFileHandle volumeHint, ref FileIdDescriptor fileId,
        uint access, FileShare share, IntPtr security, uint flags);
}
