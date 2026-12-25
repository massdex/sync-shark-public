using System.Runtime.InteropServices;

namespace SyncShark.Core.LocalFeed;

/// <summary>Registers a pair's folder with Explorer as a cloud root, and removes it again.</summary>
internal static class ExplorerRegistration
{
    private const string ProfileVersion = "1.0";
    private const int FullHydration = 2, ManualDehydration = 0, AlwaysFullPopulation = 2, FileLastWriteTime = 0x100, AllowPinning = 1;
    internal static void Register(PairDef pair, string id, byte[] context) => WithManager(manager =>
    {
        using var name = HString(InfoClass);
        Check(RoActivateInstance(name.Ptr, out var obj)); using var instance = new Ref(obj);
        var iid = InfoIid; Check(Marshal.QueryInterface(obj, in iid, out var ptr)); using var info = new Ref(ptr);
        Check(SHCreateItemFromParsingName(pair.LocalRoot, 0, ShellItemIid, out var item)); using var shell = new Ref(item);
        const int BindToHandler = 3, CreateFromByteArray = 9; // IShellItem; ICryptographicBufferStatics
        Check(shell.Slot<BindStorage>(BindToHandler)(item, 0, StorageItemHandler, FolderIid, out var folder)); using var path = new Ref(folder);
        using var buffers = Factory(BufferClass, BufferIid);
        Check(buffers.Slot<CreateBuffer>(CreateFromByteArray)(buffers.Ptr, context.Length, context, out var buf)); using var buffer = new Ref(buf);
        info.String(PutId, id); info.Put(PutPath, path.Ptr); info.Put(PutContext, buffer.Ptr);
        info.String(PutDisplay, pair.Name); info.String(PutIcon, ExplorerIcon.Resource(pair.Rules.DropboxIcon)); info.String(PutVersion, ProfileVersion);
        info.Number(PutHydration, FullHydration); info.Number(PutModifier, ManualDehydration); info.Number(PutPopulation, AlwaysFullPopulation);
        info.Number(PutInSync, FileLastWriteTime); Check(info.Slot<PutBool>(PutPinning)(ptr, AllowPinning));
        manager.Put(RegisterSlot, ptr);
    });
    internal static void Unregister(string id) => WithManager(manager => manager.String(UnregisterSlot, id));

    private static void WithManager(Action<Ref> use)
    {
        const int MultiThreaded = 1, ChangedMode = unchecked((int)0x80010106);
        int init = RoInitialize(MultiThreaded);
        if (init != ChangedMode) Check(init);
        try
        {
            using var manager = Factory(ManagerClass, ManagerIid);
            use(manager);
        }
        finally { if (init >= 0) RoUninitialize(); }
    }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr, new IntPtr(-1));

    private sealed class Ref(nint ptr, bool text = false) : IDisposable
    {
        internal nint Ptr => ptr;
        internal T Slot<T>(int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr), slot * IntPtr.Size));
        internal void Put(int slot, nint value) => Check(Slot<PutPtr>(slot)(ptr, value));
        internal void Number(int slot, int value) => Check(Slot<PutInt>(slot)(ptr, value));
        internal void String(int slot, string value) { using var str = HString(value); Put(slot, str.Ptr); }
        public void Dispose() { if (text) WindowsDeleteString(ptr); else Marshal.Release(ptr); }
    }
    private static Ref HString(string value) { Check(WindowsCreateString(value, value.Length, out var str)); return new(str, true); }
    private static Ref Factory(string name, in Guid iid) { using var str = HString(name); Check(RoGetActivationFactory(str.Ptr, iid, out var ptr)); return new(ptr); }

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

    private const string WinRt = "combase.dll";
    [DllImport(WinRt)] private static extern int RoInitialize(int apartment);
    [DllImport(WinRt)] private static extern void RoUninitialize();
    [DllImport(WinRt, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int WindowsCreateString(string value, int length, out nint text);
    [DllImport(WinRt)] private static extern int WindowsDeleteString(nint text);
    [DllImport(WinRt)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport(WinRt)] private static extern int RoActivateInstance(nint name, out nint instance);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
}
