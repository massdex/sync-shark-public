using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Request = (long Connection, long Transfer, long RequestKey);

namespace SyncShark.Core.LocalFeed;

public static partial class CloudFiles
{
    // cfapi.h STANDARD trailing-array offsets: four counts, two DWORDs, two file IDs, length;
    // root: file ID, two policy pairs, three DWORDs, two WCHAR[256] provider fields, length.
    private const int Standard = 1, FileIdentityOffset = 6 * sizeof(long) + 3 * sizeof(int),
        RootIdentityOffset = sizeof(long) + 6 * sizeof(int) + 2 * 256 * sizeof(char);
    // cfapi.h CF_CALLBACK_INFO, FETCH_DATA union prefix and CF_CALLBACK_REGISTRATION.
    [StructLayout(LayoutKind.Sequential)] private struct CallbackInfo
    {
        public int Size; public long Connection; public nint Context, VolumeGuid, VolumeDos; public int Serial;
        public long RootId; public nint RootIdentity; public int RootLength; public long FileId, FileSize;
        public nint Identity; public int Length; public nint Path; public long Transfer; public byte Priority;
        public nint Vector, Process; public long RequestKey;
        public readonly Request Request => (Connection, Transfer, RequestKey);
    }
    [StructLayout(LayoutKind.Sequential)] private struct FetchRange { public int Size, Padding, Flags; public long Offset, Length; }
    private delegate void Callback(in CallbackInfo info, nint parameters);
    [StructLayout(LayoutKind.Sequential)] private struct Registration { public int Type; public nint Function; }

    [StructLayout(LayoutKind.Sequential)] private struct Operation { public int Size, Type; public long Connection, Transfer; public nint Vector, Status; public long Request; }
    [StructLayout(LayoutKind.Sequential)] private struct TransferData { public int Size, Padding, Flags, Status; public nint Buffer; public long Offset, Length; }

    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo
    {
        public long Creation, Access, Write, Change; public FileAttributes Attributes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Metadata { public BasicInfo Basic; public long Size; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Entry
    {
        public string Name; public Metadata Metadata; public nint Identity; public int Length, Flags, Result; public long Usn;
    }

    // WinRT sync-root registration ABI.
    private delegate int PutPtr(nint self, nint arg);
    private delegate int PutInt(nint self, int value);
    private delegate int PutBool(nint self, byte value);
    private delegate int BindStorage(nint self, nint bind, in Guid handler, in Guid iid, out nint folder);
    private delegate int CreateBuffer(nint self, int count, byte[] bytes, out nint buffer);

    [DllImport(CldApi, EntryPoint = nameof(CfGetPlaceholderInfo), ExactSpelling = true)] private static extern int GetPlaceholderInfo(SafeFileHandle h, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = "CfGetSyncRootInfoByPath", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetRootInfo(string path, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = nameof(CfConnectSyncRoot), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Connect(string root, [In] Registration[] table, nint context, int flags, out long key);
    [DllImport(CldApi, EntryPoint = nameof(CfDisconnectSyncRoot), ExactSpelling = true)] private static extern int Disconnect(long key);
    [DllImport(CldApi, EntryPoint = nameof(CfReportProviderProgress), ExactSpelling = true)] private static extern int ReportProgress(long connection, long transfer, long total, long completed);
    [DllImport(CldApi, EntryPoint = nameof(CfExecute), ExactSpelling = true)] private static extern int Execute(in Operation op, in TransferData data);
    [DllImport(CldApi, EntryPoint = nameof(CfCreatePlaceholders), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Create(string parent, ref Entry entry, int count, int flags, out int done);
    [DllImport(CldApi, EntryPoint = nameof(CfConvertToPlaceholder), ExactSpelling = true)] private static extern int ConvertFile(SafeFileHandle h, byte[] blob, int length, int flags, nint usn, nint overlapped);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out BasicInfo basic, uint length);
    [DllImport(CldApi, EntryPoint = nameof(CfUpdatePlaceholder), ExactSpelling = true)] private static extern int UpdateFile(SafeFileHandle h, in Metadata meta, byte[] blob, int length, nint ranges, int count, int flags, nint usn, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfSetPinState), ExactSpelling = true)] private static extern int SetPin(SafeFileHandle h, int pin, int flags, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfHydratePlaceholder), ExactSpelling = true)] private static extern int Hydrate(SafeFileHandle h, long offset, long length, int flags, nint overlapped);
}
