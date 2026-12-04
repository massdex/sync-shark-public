using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using FileVersion = (string Rev, string Hash, long Size);
using Request = (long Connection, long Transfer, long RequestKey);

namespace SyncShark.Core.LocalFeed;

/// <summary>The Windows Cloud Files boundary. Pair-tree operations use the caller's verified handle.</summary>
public static partial class CloudFiles
{
    private const string CldApi = "cldapi.dll", Provider = "SyncShark";
    // cfapi.h: CF_PLACEHOLDER_MAX_FILE_IDENTITY_LENGTH; Dropbox content hashes are hex SHA-256.
    private const int PlaceholderIdentityLength = 4096, HashChars = SHA256.HashSizeInBytes * 2;
    private static ReadOnlySpan<byte> Marker => "SyncShark\0"u8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static int Header => Marker.Length + sizeof(long) + sizeof(ushort) + HashChars;

    /// <summary>Encodes the exact remote version for a placeholder.</summary>
    public static byte[] FormatIdentity(FileVersion version)
    {
        if (version.Size < 0 || string.IsNullOrWhiteSpace(version.Rev) || version.Hash?.Length != HashChars || !version.Hash.All(char.IsAsciiHexDigit))
            throw new ArgumentException(nameof(version));
        int length = Utf8.GetByteCount(version.Rev);
        if (length > PlaceholderIdentityLength - Header) throw new ArgumentOutOfRangeException(nameof(version));
        byte[] blob = new byte[Header + length];
        Marker.CopyTo(blob);
        BinaryPrimitives.WriteInt64LittleEndian(blob.AsSpan(Marker.Length), version.Size);
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(Marker.Length + sizeof(long)), (ushort)length);
        Encoding.ASCII.GetBytes(version.Hash, blob.AsSpan(Header - HashChars));
        Utf8.GetBytes(version.Rev, blob.AsSpan(Header));
        return blob;
    }
    /// <summary>Rejects incomplete and foreign identities without opening content.</summary>
    public static bool TryParseIdentity(ReadOnlySpan<byte> blob, out FileVersion version)
    {
        version = default;
        if (blob.Length <= Header || blob.Length > PlaceholderIdentityLength || !blob.StartsWith(Marker) ||
            BinaryPrimitives.ReadUInt16LittleEndian(blob[(Marker.Length + sizeof(long))..]) != blob.Length - Header) return false;
        long size = BinaryPrimitives.ReadInt64LittleEndian(blob[Marker.Length..]);
        string hash = Encoding.ASCII.GetString(blob.Slice(Header - HashChars, HashChars));
        if (size < 0 || !hash.All(char.IsAsciiHexDigit)) return false;
        string rev;
        try { rev = Utf8.GetString(blob[Header..]); } catch (DecoderFallbackException) { return false; }
        if (string.IsNullOrWhiteSpace(rev)) return false;
        version = (rev, hash, size); return true;
    }
    // cfapi.h STANDARD trailing-array offsets: four counts, two DWORDs, two file IDs, length;
    // root: file ID, two policy pairs, three DWORDs, two WCHAR[256] provider fields, length.
    private const int Standard = 1, FileIdentityOffset = 6 * sizeof(long) + 3 * sizeof(int),
        RootIdentityOffset = sizeof(long) + 6 * sizeof(int) + 2 * 256 * sizeof(char);
    private static ReadOnlySpan<byte> IdentityBytes(byte[] data, int used, int offset)
    {
        if (used < offset || used > data.Length) throw new InvalidDataException();
        int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset - sizeof(int)));
        if ((uint)length > used - offset) throw new InvalidDataException();
        return data.AsSpan(offset, length);
    }
    /// <summary>Reads ownership and resident byte count together on the supplied no-recall handle.</summary>
    public static (FileVersion? Version, long OnDiskBytes) CfGetPlaceholderInfo(SafeFileHandle handle) => CfGetPlaceholderInfo(handle, out _);
    internal static (FileVersion? Version, long OnDiskBytes) CfGetPlaceholderInfo(SafeFileHandle handle, out bool inSync)
    {
        byte[] data = new byte[FileIdentityOffset + PlaceholderIdentityLength + sizeof(long)];
        Check(GetPlaceholderInfo(handle, Standard, data, data.Length, out int used));
        var blob = IdentityBytes(data, used, FileIdentityOffset);
        const int InSyncOffset = 4 * sizeof(long) + sizeof(int); // CF_PLACEHOLDER_STANDARD_INFO.InSyncState
        inSync = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(InSyncOffset)) == 1;
        long disk = BinaryPrimitives.ReadInt64LittleEndian(data);
        if (disk < 0) throw new InvalidDataException();
        return (TryParseIdentity(blob, out var version) ? version : null, disk);
    }
    internal static string ShellId(string pairId)
    {
        using var user = WindowsIdentity.GetCurrent();
        return string.Join('!', Provider, user.User!.Value, Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(pairId))));
    }
    private static byte[] Context(string id) => SHA256.HashData(Utf8.GetBytes(id));
    internal static int ReadRootInfo(string root, out byte[] data, out int used)
    {
        data = new byte[RootIdentityOffset + SHA256.HashSizeInBytes + sizeof(long)];
        return GetRootInfo(root, Standard, data, data.Length, out used);
    }
    /// <summary>True for this pair's root, false for another binding, null when no binding is available.</summary>
    public static bool? Binding(string root, string pairId) => Binding(root, pairId, out _);
    /// <summary>Reads volume support and binding from the same Cloud Files query.</summary>
    public static bool? Binding(string root, string pairId, out bool supported)
    {
        int hr = ReadRootInfo(root, out var data, out int used);
        var result = DecodeBinding(hr, root, pairId, data, used);
        supported = result.Supported;
        return result.Binding;
    }
    internal static (bool Supported, bool? Binding) DecodeBinding(int hr, string root, string pairId, byte[] data, int used)
    {
        const int InvalidFunction = unchecked((int)0x80070001); // HRESULT_FROM_WIN32(ERROR_INVALID_FUNCTION)
        const int NotUnderRoot = unchecked((int)0x80070186), MoreData = unchecked((int)0x800700EA), Insufficient = unchecked((int)0x8007007A);
        if (hr == InvalidFunction) return (false, null);
        if (hr == NotUnderRoot) return (true, null);
        if (hr is MoreData or Insufficient) return (true, false); // A larger identity cannot be ours.
        Check(hr);
        if (!IdentityBytes(data, used, RootIdentityOffset).SequenceEqual(Context(ShellId(pairId)))) return (true, false);
        using var handle = DriveIdentity.Open(root);
        return (true, unchecked((ulong)BinaryPrimitives.ReadInt64LittleEndian(data)) == DriveIdentity.FromHandle(handle).FileId);
    }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr, new IntPtr(-1));
    private const string ProfileVersion = "1.0";
    private const int FullHydration = 2, ManualDehydration = 0, AlwaysFullPopulation = 2, FileLastWriteTime = 0x100, AllowPinning = 1;
    private static IEnumerable<string> DropboxExecutables()
    {
        const string appPath = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Dropbox.exe";
        foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            if (Microsoft.Win32.Registry.GetValue(hive + appPath, "", null) is string path) yield return path.Trim('"');
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
            if (Environment.GetFolderPath(folder) is { Length: > 0 } root) yield return Path.Combine(root, "Dropbox", "Client", "Dropbox.exe");
    }
    internal static string IconResource(bool dropbox, IEnumerable<string> candidates)
    {
        var executable = dropbox ? candidates.FirstOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path)) : null;
        return (executable ?? Environment.ProcessPath ?? throw new InvalidOperationException(nameof(Environment.ProcessPath))) + ",0";
    }
    /// <summary>Registers the pair's Explorer-integrated root with manual dehydration.</summary>
    public static void Register(PairDef pair) => ShellRegistration(pair.Id, pair);
    /// <summary>Unregisters this pair's per-user shell identity after materialization and disconnect.</summary>
    public static void Unregister(string pairId) => ShellRegistration(pairId, null);

    // net8.0-windows has no WinRT projection. Use the SDK interfaces without a second runtime or a shell process.
    private const string ManagerClass = "Windows.Storage.Provider.StorageProviderSyncRootManager", InfoClass = "Windows.Storage.Provider.StorageProviderSyncRootInfo",
        BufferClass = "Windows.Security.Cryptography.CryptographicBuffer";
    private static readonly Guid ManagerIid = new("3e99fbbf-8fe3-4b40-abc7-f6fc3d74c98e"), InfoIid = new("7c1305c4-99f9-41ac-8904-ab055d654926"),
        BufferIid = new("320b7e22-3cb0-4cdf-8663-1d28910065eb"), ShellItemIid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
        StorageItemHandler = new("404e2109-77d2-4699-a5a0-4fdf10db9837"), FolderIid = new("72d1cb78-b3ef-4f75-a80b-6fd9dae2944b");
    // windows.storage.provider.h: IStorageProviderSyncRootManagerStatics and IStorageProviderSyncRootInfo.
    private const int RegisterSlot = 6, UnregisterSlot = 7, PutId = 7, PutContext = 9, PutPath = 11, PutDisplay = 13, PutIcon = 15,
        PutHydration = 17, PutModifier = 19, PutPopulation = 21, PutInSync = 23, PutVersion = 29, PutPinning = 33;
    private delegate int PutPtr(nint self, nint arg);
    private delegate int PutInt(nint self, int value);
    private delegate int PutBool(nint self, byte value);
    private delegate int BindStorage(nint self, nint bind, in Guid handler, in Guid iid, out nint folder);
    private delegate int CreateBuffer(nint self, int count, byte[] bytes, out nint buffer);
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
    private static void ShellRegistration(string pairId, PairDef? pair)
    {
        const int MultiThreaded = 1, ChangedMode = unchecked((int)0x80010106);
        int init = RoInitialize(MultiThreaded);
        if (init != ChangedMode) Check(init);
        try
        {
            using var manager = Factory(ManagerClass, ManagerIid);
            string id = ShellId(pairId);
            if (pair is null) { manager.String(UnregisterSlot, id); return; }
            using var name = HString(InfoClass);
            Check(RoActivateInstance(name.Ptr, out var obj)); using var instance = new Ref(obj);
            var iid = InfoIid; Check(Marshal.QueryInterface(obj, ref iid, out var ptr)); using var info = new Ref(ptr);
            Check(SHCreateItemFromParsingName(pair.LocalRoot, 0, ShellItemIid, out var item)); using var shell = new Ref(item);
            const int BindToHandler = 3, CreateFromByteArray = 9; // IShellItem; ICryptographicBufferStatics
            Check(shell.Slot<BindStorage>(BindToHandler)(item, 0, StorageItemHandler, FolderIid, out var folder)); using var path = new Ref(folder);
            using var buffers = Factory(BufferClass, BufferIid); var bytes = Context(id);
            Check(buffers.Slot<CreateBuffer>(CreateFromByteArray)(buffers.Ptr, bytes.Length, bytes, out var buf)); using var context = new Ref(buf);
            info.String(PutId, id); info.Put(PutPath, path.Ptr); info.Put(PutContext, context.Ptr);
            info.String(PutDisplay, pair.Name); info.String(PutIcon, IconResource(pair.Rules.DropboxIcon, DropboxExecutables())); info.String(PutVersion, ProfileVersion);
            info.Number(PutHydration, FullHydration); info.Number(PutModifier, ManualDehydration); info.Number(PutPopulation, AlwaysFullPopulation);
            info.Number(PutInSync, FileLastWriteTime); Check(info.Slot<PutBool>(PutPinning)(ptr, AllowPinning));
            manager.Put(RegisterSlot, ptr);
        }
        finally { if (init >= 0) RoUninitialize(); }
    }

    // One pair of delegates per connected root; Windows owns the function pointers until disconnect returns.
    private static readonly ConcurrentDictionary<long, (Callback Fetch, Callback Cancel)> Connections = new();
    /// <summary>Dispatches fetch and cancel requests; callbacks must return promptly and retain no native pointers.</summary>
    public static long CfConnectSyncRoot(string root, Action<Request, string, FileVersion?, long, long> fetch, Action<Request> cancel, ILog log)
    {
        ArgumentNullException.ThrowIfNull(fetch); ArgumentNullException.ThrowIfNull(cancel); ArgumentNullException.ThrowIfNull(log);
        void LogError(Exception error)
        {
            try { log.Line(error.ToString()); }
            catch (Exception) { /* A broken sink cannot unwind into Windows or prevent fetch failure completion. */ }
        }
        void Fetch(in CallbackInfo i, nint parameters)
        {
            var range = Marshal.PtrToStructure<FetchRange>(parameters);
            try
            {
                FileVersion? version = null;
                if (i.Identity != 0 && i.Length is > 0 and <= PlaceholderIdentityLength)
                {
                    byte[] blob = new byte[i.Length]; Marshal.Copy(i.Identity, blob, 0, blob.Length);
                    if (TryParseIdentity(blob, out var parsed)) version = parsed;
                }
                string path = Marshal.PtrToStringUni(i.VolumeDos) + Marshal.PtrToStringUni(i.Path);
                fetch(i.Request, path, version, range.Offset, range.Length);
            }
            catch (Exception ex)
            {
                LogError(ex);
                try { CfExecute(i.Request, range.Offset, range.Length, null); }
                catch (Exception failure) { LogError(failure); }
            }
        }
        void Cancel(in CallbackInfo i, nint _) { try { cancel(i.Request); } catch (Exception ex) { LogError(ex); } }
        Callback onFetch = Fetch, onCancel = Cancel;
        const int FetchData = 0, CancelFetchData = 2, End = -1, RequireFullPath = 4;
        Registration[] table = [new() { Type = FetchData, Function = Marshal.GetFunctionPointerForDelegate(onFetch) },
            new() { Type = CancelFetchData, Function = Marshal.GetFunctionPointerForDelegate(onCancel) }, new() { Type = End }];
        Check(Connect(root, table, 0, RequireFullPath, out long key));
        Connections[key] = (onFetch, onCancel); return key;
    }
    /// <summary>Disconnects the provider and releases the callbacks once Windows has drained them.</summary>
    public static void CfDisconnectSyncRoot(long connection) { Check(Disconnect(connection)); Connections.TryRemove(connection, out _); }

    /// <summary>Completes a verified range; a null buffer reports failure and transfers no data.</summary>
    public static void CfExecute(Request request, long offset, long length, byte[]? bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset); ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (bytes is not null && length > bytes.LongLength) throw new ArgumentOutOfRangeException(nameof(length));
        const int Transfer = 0, CloudFileUnsuccessful = unchecked((int)0xC000CF12); // ntstatus.h
        var op = new Operation { Size = Marshal.SizeOf<Operation>(), Type = Transfer, Connection = request.Connection, Transfer = request.Transfer, Request = request.RequestKey };
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var data = new TransferData { Size = Marshal.SizeOf<TransferData>(), Buffer = pin.AddrOfPinnedObject(), Offset = offset, Length = length,
                Status = bytes is null ? CloudFileUnsuccessful : 0 };
            Check(Execute(in op, in data));
        }
        finally { pin.Free(); }
    }
    /// <summary>Creates one non-replacing file in its immediate parent with the supplied UTC timestamp.</summary>
    public static void CfCreatePlaceholders(string parent, string leaf, FileVersion version, DateTimeOffset modified)
    {
        if (string.IsNullOrEmpty(leaf) || leaf is "." or ".." || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException(nameof(leaf));
        var blob = FormatIdentity(version); var pin = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            const int CreateMarkInSync = 2;
            long time = modified.ToFileTime();
            var entry = new Entry { Name = leaf, Metadata = new() { Basic = new() { Creation = time, Access = time, Write = time, Change = time, Attributes = FileAttributes.Normal }, Size = version.Size },
                Identity = pin.AddrOfPinnedObject(), Length = blob.Length, Flags = CreateMarkInSync };
            Check(Create(parent, ref entry, 1, 0, out int done)); Check(entry.Result);
            if (done != 1) throw new IOException();
        }
        finally { pin.Free(); }
    }
    /// <summary>Converts and releases the file already verified under writer exclusion.</summary>
    public static void CfConvertToPlaceholder(SafeFileHandle handle, FileVersion version, bool dehydrate)
    {
        const int ConvertMarkInSync = 1, ConvertDehydrate = 2;
        var blob = FormatIdentity(version); Check(ConvertFile(handle, blob, blob.Length, ConvertMarkInSync | (dehydrate ? ConvertDehydrate : 0), 0, 0));
    }
    /// <summary>Updates the verified file's identity, metadata and in-sync state, optionally releasing its content.</summary>
    public static void CfUpdatePlaceholder(SafeFileHandle handle, FileVersion version, DateTimeOffset modified, bool dehydrate)
    {
        const int UpdateMarkInSync = 2, UpdateDehydrate = 4, PassthroughFsMetadata = 0x100;
        var blob = FormatIdentity(version);
        const int FileBasicInfo = 0; // minwinbase.h: FILE_INFO_BY_HANDLE_CLASS
        if (!GetFileInformationByHandleEx(handle, FileBasicInfo, out BasicInfo basic, (uint)Marshal.SizeOf<BasicInfo>()))
            throw LocalNative.Native(Marshal.GetLastWin32Error());
        basic.Write = modified.ToFileTime();
        var meta = new Metadata { Basic = basic, Size = version.Size };
        Check(UpdateFile(handle, in meta, blob, blob.Length, 0, 0, UpdateMarkInSync | PassthroughFsMetadata | (dehydrate ? UpdateDehydrate : 0), 0, 0));
    }
    internal static void CfUpdatePlaceholder(SafeFileHandle handle, FileVersion version)
    {
        const int UpdateMarkInSync = 2; // CF_UPDATE_FLAG_MARK_IN_SYNC
        var blob = FormatIdentity(version);
        Check(UpdateIdentity(handle, 0, blob, blob.Length, 0, 0, UpdateMarkInSync, 0, 0));
    }
    internal static void SetNotInSync(SafeFileHandle handle) => Check(CfSetInSyncState(handle, 0, 0, 0));
    [DllImport(CldApi, ExactSpelling = true)] private static extern int CfSetInSyncState(SafeFileHandle h, int state, int flags, nint usn);
    [DllImport(CldApi, EntryPoint = nameof(CfUpdatePlaceholder), ExactSpelling = true)] private static extern int UpdateIdentity(SafeFileHandle h, nint meta, byte[] blob, int length, nint ranges, int count, int flags, nint usn, nint overlapped);
    /// <summary>Sets the requested pin intent on the held item and its descendants.</summary>
    public static void CfSetPinState(SafeFileHandle handle, bool pinned)
    {
        const int Pinned = 1, Unpinned = 2, Recurse = 1; Check(SetPin(handle, pinned ? Pinned : Unpinned, Recurse, 0));
    }
    /// <summary>Requests the entire file's data through the connected provider.</summary>
    public static void CfHydratePlaceholder(SafeFileHandle handle) { const long ToEndOfFile = -1; Check(Hydrate(handle, 0, ToEndOfFile, 0, 0)); }

    [DllImport(CldApi, EntryPoint = nameof(CfGetPlaceholderInfo), ExactSpelling = true)] private static extern int GetPlaceholderInfo(SafeFileHandle h, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = "CfGetSyncRootInfoByPath", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetRootInfo(string path, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = nameof(CfConnectSyncRoot), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Connect(string root, [In] Registration[] table, nint context, int flags, out long key);
    [DllImport(CldApi, EntryPoint = nameof(CfDisconnectSyncRoot), ExactSpelling = true)] private static extern int Disconnect(long key);
    [DllImport(CldApi, EntryPoint = nameof(CfExecute), ExactSpelling = true)] private static extern int Execute(in Operation op, in TransferData data);
    [DllImport(CldApi, EntryPoint = nameof(CfCreatePlaceholders), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Create(string parent, ref Entry entry, int count, int flags, out int done);
    [DllImport(CldApi, EntryPoint = nameof(CfConvertToPlaceholder), ExactSpelling = true)] private static extern int ConvertFile(SafeFileHandle h, byte[] blob, int length, int flags, nint usn, nint overlapped);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out BasicInfo basic, uint length);
    [DllImport(CldApi, EntryPoint = nameof(CfUpdatePlaceholder), ExactSpelling = true)] private static extern int UpdateFile(SafeFileHandle h, in Metadata meta, byte[] blob, int length, nint ranges, int count, int flags, nint usn, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfSetPinState), ExactSpelling = true)] private static extern int SetPin(SafeFileHandle h, int pin, int flags, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfHydratePlaceholder), ExactSpelling = true)] private static extern int Hydrate(SafeFileHandle h, long offset, long length, int flags, nint overlapped);
    private const string WinRt = "combase.dll";
    [DllImport(WinRt)] private static extern int RoInitialize(int apartment);
    [DllImport(WinRt)] private static extern void RoUninitialize();
    [DllImport(WinRt, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int WindowsCreateString(string value, int length, out nint text);
    [DllImport(WinRt)] private static extern int WindowsDeleteString(nint text);
    [DllImport(WinRt)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport(WinRt)] private static extern int RoActivateInstance(nint name, out nint instance);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
}
