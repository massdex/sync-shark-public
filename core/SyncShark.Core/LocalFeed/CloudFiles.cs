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
public static class CloudFiles
{
    private const string CldApi = "cldapi.dll", Provider = "SyncShark";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static ReadOnlySpan<byte> IdentityBytes(byte[] data, int used, int offset)
    {
        // -1, which never fits, when the reply is too short to hold a length.
        int length = used < offset || used > data.Length ? -1 : BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset - sizeof(int)));
        if ((uint)length > used - offset) throw new InvalidDataException(Text.Get(TextKey.CloudIdentityInvalid,
            (TextArg.Total, length.ToString()), (TextArg.Count, used.ToString()), (TextArg.Value, offset.ToString())));
        return data.AsSpan(offset, length);
    }
    internal static bool IsInSync(FileAttributes attributes,uint tag) => (CfGetPlaceholderStateFromAttributeTag(attributes,tag) & InSyncState) != 0;
    private const uint InSyncState = 0x8; // cfapi.h CF_PLACEHOLDER_STATE_IN_SYNC
    [DllImport(CldApi, ExactSpelling = true)] private static extern uint CfGetPlaceholderStateFromAttributeTag(FileAttributes attributes,uint tag);
    /// <summary>Reads ownership and resident byte count together on the supplied no-recall handle.</summary>
    public static (FileVersion? Version, long OnDiskBytes) CfGetPlaceholderInfo(SafeFileHandle handle) => CfGetPlaceholderInfo(handle, out _);
    internal static (FileVersion? Version, long OnDiskBytes) CfGetPlaceholderInfo(SafeFileHandle handle, out bool inSync) => CfGetPlaceholderInfo(handle, out inSync, out _);
    internal static (FileVersion? Version, long OnDiskBytes) CfGetPlaceholderInfo(SafeFileHandle handle, out bool inSync, out bool ownedFolder)
    {
        byte[] data = new byte[FileIdentityOffset + PlaceholderIdentity.MaxLength + sizeof(long)];
        Check(GetPlaceholderInfo(handle, Standard, data, data.Length, out int used));
        var blob = IdentityBytes(data, used, FileIdentityOffset);
        ownedFolder = blob.SequenceEqual(PlaceholderIdentity.Marker);
        const int InSyncOffset = 4 * sizeof(long) + sizeof(int); // CF_PLACEHOLDER_STANDARD_INFO.InSyncState
        inSync = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(InSyncOffset)) == 1;
        long disk = BinaryPrimitives.ReadInt64LittleEndian(data);
        if (disk < 0) throw new InvalidDataException(Text.Get(TextKey.WindowsReplyInvalid,
            (TextArg.Operation, nameof(CfGetPlaceholderInfo)), (TextArg.Name, nameof(disk)), (TextArg.Value, disk.ToString())));
        return (PlaceholderIdentity.TryParse(blob, out var version) ? version : null, disk);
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
    public static bool? Binding(string root, string pairId) => Binding(root, pairId, out _, out _);
    /// <summary>Reads volume support and binding from the same Cloud Files query. status is that query's native HRESULT, set before
    /// any failure is thrown.</summary>
    public static bool? Binding(string root, string pairId, out bool supported, out int status)
    {
        int hr = status = ReadRootInfo(root, out var data, out int used);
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
    /// <summary>Registers the pair's Explorer-integrated root with manual dehydration.</summary>
    public static void Register(PairDef pair)
    {
        var id = ShellId(pair.Id);
        ExplorerRegistration.Register(pair, id, Context(id));
    }
    /// <summary>Unregisters this pair's per-user shell identity after materialization and disconnect.</summary>
    public static void Unregister(string pairId) => ExplorerRegistration.Unregister(ShellId(pairId));

    // The delegates of each connected root. Windows can still run one when disconnect returns, after its last answer, so the caller lets them all end before it disconnects.
    private static readonly ConcurrentDictionary<long, (Callback Fetch, Callback Cancel, Callback? Rename)> Connections = new();
    /// <summary>Dispatches fetch and cancel requests; callbacks must return promptly and retain no native pointers. With <paramref name="rename"/> Windows also
    /// asks before another program moves an item: it gets both full names and gives its answer once, before it returns. The file's number is null when there is
    /// nothing to look up and the answer is yes: a folder, or one end outside the root.</summary>
    public static long CfConnectSyncRoot(string root, Action<Request, string, FileVersion?, long, long> fetch, Action<Request> cancel, ILog log,
        Action<Request, string, string, long?, Action<bool>>? rename = null)
    {
        ArgumentNullException.ThrowIfNull(fetch); ArgumentNullException.ThrowIfNull(cancel); ArgumentNullException.ThrowIfNull(log);
        void LogError(Exception error, string operation = nameof(CfConnectSyncRoot))
        {
            try { log.Result(operation, error.GetType().Name); }
            catch (Exception) { /* A broken sink cannot unwind into Windows or prevent fetch failure completion. */ }
        }
        void Fetch(in CallbackInfo i, nint parameters)
        {
            var range = Marshal.PtrToStructure<FetchRange>(parameters);
            try
            {
                FileVersion? version = null;
                if (i.Identity != 0 && i.Length is > 0 and <= PlaceholderIdentity.MaxLength)
                {
                    byte[] blob = new byte[i.Length]; Marshal.Copy(i.Identity, blob, 0, blob.Length);
                    if (PlaceholderIdentity.TryParse(blob, out var parsed)) version = parsed;
                }
                fetch(i.Request, Full(i, i.Path), version, range.Offset, range.Length);
            }
            catch (Exception ex)
            {
                LogError(ex);
                try { CfExecute(i.Request, range.Offset, range.Length, null); }
                catch (Exception failure) { LogError(failure); }
            }
        }
        void Cancel(in CallbackInfo i, nint _) { try { cancel(i.Request); } catch (Exception ex) { LogError(ex); } }
        void Rename(in CallbackInfo i, nint parameters)
        {
            const int IsDirectory = 1, InsideRoot = 2 | 4; // cfapi.h CF_CALLBACK_RENAME_FLAGS: IS_DIRECTORY, SOURCE_IN_SCOPE | TARGET_IN_SCOPE
            var request = i.Request; string from = "", to = ""; long? file = null;
            try
            {
                var move = Marshal.PtrToStructure<RenameTarget>(parameters);
                (from, to) = (Full(i, i.Path), Full(i, move.Path));
                if ((move.Flags & (IsDirectory | InsideRoot)) == InsideRoot) file = i.FileId;
            }
            catch (Exception ex) { LogError(ex, nameof(Rename)); }
            try { rename!(request, from, to, file, allow => CfExecute(request, allow)); }
            catch (Exception ex) { LogError(ex, nameof(Rename)); }
        }
        Callback onFetch = Fetch, onCancel = Cancel; Callback? onRename = rename is null ? null : new Callback(Rename);
        const int FetchData = 0, CancelFetchData = 2, NotifyRename = 11, End = -1, RequireFullPath = 4;
        Registration[] table = [new() { Type = FetchData, Function = Marshal.GetFunctionPointerForDelegate(onFetch) },
            new() { Type = CancelFetchData, Function = Marshal.GetFunctionPointerForDelegate(onCancel) },
            new() { Type = onRename is null ? End : NotifyRename, Function = onRename is null ? 0 : Marshal.GetFunctionPointerForDelegate(onRename) }, new() { Type = End }];
        Check(Connect(root, table, 0, RequireFullPath, out long key));
        Connections[key] = (onFetch, onCancel, onRename); return key;
    }
    private static string Full(in CallbackInfo i, nint path) => Marshal.PtrToStringUni(i.VolumeDos) + Marshal.PtrToStringUni(path);
    /// <summary>Disconnects the provider and releases the callbacks. Windows does not wait for one that still runs after its last answer: the caller has waited for them all.</summary>
    public static void CfDisconnectSyncRoot(long connection) { Check(Disconnect(connection)); Connections.TryRemove(connection, out _); }

    /// <summary>Reports staged bytes without transferring unverified data.</summary>
    public static void CfReportProviderProgress(long connection, long transfer, long total, long completed) =>
        Check(ReportProgress(connection, transfer, total, completed));

    /// <summary>Completes a verified range; a null buffer reports failure and transfers no data.</summary>
    public static void CfExecute(Request request, long offset, long length, byte[]? bytes, Exception? error = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset); ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (bytes is not null && length > bytes.LongLength) throw new ArgumentOutOfRangeException(nameof(length));
        const int Transfer = 0, CloudFileInsufficientResources = unchecked((int)0xC000CF10); // ntstatus.h
        var op = Respond(request, Transfer);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var data = new TransferData { Size = Marshal.SizeOf<TransferData>(), Buffer = pin.AddrOfPinnedObject(), Offset = offset, Length = length,
                Status = bytes is not null ? Success : error != null && InsufficientSpaceException.IsDiskFull(error) ? CloudFileInsufficientResources : CloudFileUnsuccessful };
            Check(Execute(in op, in data));
        }
        finally { pin.Free(); }
    }
    // Answers a rename question once. Success says that Windows took the answer, not that the file has moved.
    private static void CfExecute(Request request, bool allow)
    {
        const int AckRename = 7;
        var op = Respond(request, AckRename);
        var answer = new RenameAnswer { Size = Marshal.SizeOf<RenameAnswer>(), Status = allow ? Success : CloudFileUnsuccessful };
        Check(Execute(in op, in answer));
    }
    private const int Success = 0, CloudFileUnsuccessful = unchecked((int)0xC000CF12); // ntstatus.h: STATUS_SUCCESS, STATUS_CLOUD_FILE_UNSUCCESSFUL
    private static Operation Respond(Request request, int type) =>
        new() { Size = Marshal.SizeOf<Operation>(), Type = type, Connection = request.Connection, Transfer = request.Transfer, Request = request.RequestKey };
    /// <summary>Creates one non-replacing file in its immediate parent with the supplied UTC timestamp.</summary>
    public static void CfCreatePlaceholders(string parent, string leaf, FileVersion version, DateTimeOffset modified)
    {
        if (string.IsNullOrEmpty(leaf) || leaf is "." or ".." || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException(null, nameof(leaf));
        var blob = PlaceholderIdentity.Format(version); var pin = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            const int CreateMarkInSync = 2;
            long time = modified.ToFileTime();
            var entry = new Entry { Name = leaf, Metadata = new() { Basic = new() { Creation = time, Access = time, Write = time, Change = time, Attributes = FileAttributes.Normal }, Size = version.Size },
                Identity = pin.AddrOfPinnedObject(), Length = blob.Length, Flags = CreateMarkInSync };
            Check(Create(parent, ref entry, 1, 0, out int done)); Check(entry.Result);
            if (done != 1) throw new IOException(Text.Get(TextKey.WindowsReplyInvalid,
                (TextArg.Operation, nameof(CfCreatePlaceholders)), (TextArg.Name, nameof(done)), (TextArg.Value, done.ToString())));
        }
        finally { pin.Free(); }
    }
    /// <summary>Converts and releases the file already verified under writer exclusion.</summary>
    public static void CfConvertToPlaceholder(SafeFileHandle handle, FileVersion? version, bool dehydrate)
    {
        const int ConvertMarkInSync = 1, ConvertDehydrate = 2;
        var blob = PlaceholderIdentity.Format(version); Check(ConvertFile(handle, blob, blob.Length, ConvertMarkInSync | (dehydrate ? ConvertDehydrate : 0), 0, 0));
    }
    /// <summary>Updates the verified file's identity, metadata and in-sync state, optionally releasing its content.</summary>
    public static void CfUpdatePlaceholder(SafeFileHandle handle, FileVersion version, DateTimeOffset modified, bool dehydrate)
    {
        const int UpdateMarkInSync = 2, UpdateDehydrate = 4, PassthroughFsMetadata = 0x100;
        var blob = PlaceholderIdentity.Format(version);
        var basic = LocalNative.TimesOf(handle);
        basic.Write = modified.ToFileTime();
        var meta = new Metadata { Basic = basic, Size = version.Size };
        Check(UpdateFile(handle, in meta, blob, blob.Length, 0, 0, UpdateMarkInSync | PassthroughFsMetadata | (dehydrate ? UpdateDehydrate : 0), 0, 0));
    }
    internal static void CfUpdatePlaceholder(SafeFileHandle handle, FileVersion? version)
    {
        const int UpdateMarkInSync = 2; // CF_UPDATE_FLAG_MARK_IN_SYNC
        var blob = PlaceholderIdentity.Format(version);
        Check(UpdateIdentity(handle, 0, blob, blob.Length, 0, 0, UpdateMarkInSync, 0, 0));
    }
    internal static void CfSetInSyncState(SafeFileHandle handle, bool inSync) => Check(CfSetInSyncState(handle, inSync ? 1 : 0, 0, 0));
    [DllImport(CldApi, ExactSpelling = true)] private static extern int CfSetInSyncState(SafeFileHandle h, int state, int flags, nint usn);
    [DllImport(CldApi, EntryPoint = nameof(CfUpdatePlaceholder), ExactSpelling = true)] private static extern int UpdateIdentity(SafeFileHandle h, nint meta, byte[] blob, int length, nint ranges, int count, int flags, nint usn, nint overlapped);
    internal static void CfSetPinState(SafeFileHandle handle, PinState state)
    {
        const int Recurse = 1; // cfapi.h CF_SET_PIN_FLAG_RECURSE
        Check(SetPin(handle, (int)state, state is PinState.Pinned or PinState.Unpinned ? Recurse : 0, 0));
    }
    /// <summary>Requests the entire file's data through the connected provider.</summary>
    public static void CfHydratePlaceholder(SafeFileHandle handle)
    {
        const long ToEndOfFile = -1;
        // CFAPI normalizes non-cloud failure statuses. Our provider uses insufficient resources only for a full staging volume.
        const int ProviderInsufficientResources = unchecked((int)0x80070183); // HRESULT_FROM_WIN32(ERROR_CLOUD_FILE_INSUFFICIENT_RESOURCES)
        int hr = Hydrate(handle, 0, ToEndOfFile, 0, 0);
        if (hr == ProviderInsufficientResources) throw new InsufficientSpaceException(Marshal.GetExceptionForHR(hr, new IntPtr(-1))!);
        Check(hr);
    }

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
    [StructLayout(LayoutKind.Sequential)] private struct RenameTarget { public int Size, Padding, Flags; public nint Path; }
    private delegate void Callback(in CallbackInfo info, nint parameters);
    [StructLayout(LayoutKind.Sequential)] private struct Registration { public int Type; public nint Function; }

    [StructLayout(LayoutKind.Sequential)] private struct Operation { public int Size, Type; public long Connection, Transfer; public nint Vector, Status; public long Request; }
    [StructLayout(LayoutKind.Sequential)] private struct TransferData { public int Size, Padding, Flags, Status; public nint Buffer; public long Offset, Length; }
    [StructLayout(LayoutKind.Sequential)] private struct RenameAnswer { public int Size, Padding, Flags, Status; }

    [StructLayout(LayoutKind.Sequential)] private struct Metadata { public LocalNative.BasicInfo Basic; public long Size; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Entry
    {
        public string Name; public Metadata Metadata; public nint Identity; public int Length, Flags, Result; public long Usn;
    }

    [DllImport(CldApi, EntryPoint = nameof(CfGetPlaceholderInfo), ExactSpelling = true)] private static extern int GetPlaceholderInfo(SafeFileHandle h, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = "CfGetSyncRootInfoByPath", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetRootInfo(string path, int kind, [Out] byte[] data, int length, out int used);
    [DllImport(CldApi, EntryPoint = nameof(CfConnectSyncRoot), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Connect(string root, [In] Registration[] table, nint context, int flags, out long key);
    [DllImport(CldApi, EntryPoint = nameof(CfDisconnectSyncRoot), ExactSpelling = true)] private static extern int Disconnect(long key);
    [DllImport(CldApi, EntryPoint = nameof(CfReportProviderProgress), ExactSpelling = true)] private static extern int ReportProgress(long connection, long transfer, long total, long completed);
    [DllImport(CldApi, EntryPoint = nameof(CfExecute), ExactSpelling = true)] private static extern int Execute(in Operation op, in TransferData data);
    [DllImport(CldApi, EntryPoint = nameof(CfExecute), ExactSpelling = true)] private static extern int Execute(in Operation op, in RenameAnswer answer);
    [DllImport(CldApi, EntryPoint = nameof(CfCreatePlaceholders), CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int Create(string parent, ref Entry entry, int count, int flags, out int done);
    [DllImport(CldApi, EntryPoint = nameof(CfConvertToPlaceholder), ExactSpelling = true)] private static extern int ConvertFile(SafeFileHandle h, byte[] blob, int length, int flags, nint usn, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfUpdatePlaceholder), ExactSpelling = true)] private static extern int UpdateFile(SafeFileHandle h, in Metadata meta, byte[] blob, int length, nint ranges, int count, int flags, nint usn, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfSetPinState), ExactSpelling = true)] private static extern int SetPin(SafeFileHandle h, int pin, int flags, nint overlapped);
    [DllImport(CldApi, EntryPoint = nameof(CfHydratePlaceholder), ExactSpelling = true)] private static extern int Hydrate(SafeFileHandle h, long offset, long length, int flags, nint overlapped);
}
