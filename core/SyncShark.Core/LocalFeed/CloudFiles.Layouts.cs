using System.Runtime.InteropServices;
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

    // The Windows TFM without a platform version has no WinRT projection. Use the SDK interfaces without a second runtime or a shell process.
    private const string ManagerClass = "Windows.Storage.Provider.StorageProviderSyncRootManager", InfoClass = "Windows.Storage.Provider.StorageProviderSyncRootInfo",
        BufferClass = "Windows.Security.Cryptography.CryptographicBuffer";
    private static readonly Guid ManagerIid = new("3e99fbbf-8fe3-4b40-abc7-f6fc3d74c98e"), InfoIid = new("7c1305c4-99f9-41ac-8904-ab055d654926"),
        BufferIid = new("320b7e22-3cb0-4cdf-8663-1d28910065eb"), ShellItemIid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
        StorageItemHandler = new("404e2109-77d2-4699-a5a0-4fdf10db9837"), FolderIid = new("72d1cb78-b3ef-4f75-a80b-6fd9dae2944b");
    // windows.storage.provider.h: IStorageProviderSyncRootManagerStatics and IStorageProviderSyncRootInfo.
    private const int RegisterSlot = 6, UnregisterSlot = 7, PutId = 7, PutContext = 9, PutPath = 11, PutDisplay = 13, PutIcon = 15,
        PutHydration = 17, PutModifier = 19, PutPopulation = 21, PutInSync = 23, PutVersion = 29, PutPinning = 33;
    // WinRT sync-root registration ABI.
    private delegate int PutPtr(nint self, nint arg);
    private delegate int PutInt(nint self, int value);
    private delegate int PutBool(nint self, byte value);
    private delegate int BindStorage(nint self, nint bind, in Guid handler, in Guid iid, out nint folder);
    private delegate int CreateBuffer(nint self, int count, byte[] bytes, out nint buffer);

}
