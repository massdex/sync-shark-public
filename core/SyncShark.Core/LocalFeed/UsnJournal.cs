using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static SyncShark.Core.Contracts.LocalErrors;
using System.Text;

namespace SyncShark.Core.LocalFeed;

/// <summary>Reads volume coverage and cancellable raw pages; proves publication on a held file only.</summary>
public sealed class UsnJournal : IVolumeJournal
{
    private const uint FsctlReadUsnJournal = 0x000900bb, FsctlReadUnprivilegedUsnJournal = 0x000903ab;
    // winioctl.h READ_USN_JOURNAL_DATA_V0: field offsets after StartUsn, and the 40 bytes of the whole request.
    private const int ReasonMaskOffset = 8, RecordWaitOffset = 16, BytesToWaitForOffset = 24, RequestJournalIdOffset = 32, ReadJournalDataBytes = 40;
    // winioctl.h USN_RECORD_V2: field offsets after RecordLength; the fixed header ends where FileName starts.
    private const int MajorVersionOffset = 4, FileIdOffset = 8, ParentIdOffset = 16, UsnOffset = 24, ReasonOffset = 40,
        FileAttributesOffset = 52, NameLengthOffset = 56, NameStartOffset = 58, UsnRecordHeaderBytes = 60;
    private const ushort UsnRecordVersion2 = 2; // winioctl.h USN_RECORD_V2.MajorVersion
    // winerror.h ERROR_INVALID_USER_BUFFER = 1784. A waiting read has been seen to fail with it once and then succeed, so it is read once more.
    private const int ErrorInvalidUserBuffer = 1784;
    // winerror.h ERROR_JOURNAL_DELETE_IN_PROGRESS, ERROR_JOURNAL_NOT_ACTIVE, ERROR_JOURNAL_ENTRY_DELETED.
    internal const int ErrorJournalDeleteInProgress = 1178;
    internal const int ErrorJournalNotActive = 1179;
    private const int ErrorJournalEntryDeleted = 1181;
    /// <summary>The retained inclusive continuation range from one volume query.</summary>
    public (ulong First,JournalPosition Tail) Retained(string root) => JournalDevice.TryQueryJournalState(root,out var state,out var error)
        ? (Math.Max(state.FirstUsn,state.LowestValidUsn),new(state.JournalId,state.NextUsn)) : throw Failure(NtfsUsnPageStatus.Unavailable,error);

    internal static JournalSourceException Failure(NtfsUsnPageStatus status,int? error) =>
        new(Text.Get(TextKey.JournalSourceFailed,(TextArg.Reason,status.ToString()),(TextArg.Value,error?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)));

    /// <summary>A null end waits for changes; a finite end never waits for a later arrival.</summary>
    public Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
    {
        if (end!=null && end.JournalId!=from.JournalId)
        {
            var current=Retained(root).Tail;
            if (current.JournalId==from.JournalId) throw Failure(NtfsUsnPageStatus.Unavailable,null);
            return Task.FromResult(new NtfsUsnPage(NtfsUsnPageStatus.JournalChanged,from.NextUsn,null));
        }
        return ReadChangePageAsync(root,from.JournalId,from.NextUsn,end?.NextUsn,end is null,bytes,ct);
    }

    private static async Task<NtfsUsnPage> ReadChangePageAsync(string rootPath, ulong journalId, ulong fromNextUsn,
        ulong? throughNextUsn, bool waitForChange,
        int pageBufferBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!JournalDevice.TryGetVolumePath(rootPath, out var volumePath))
            return new NtfsUsnPage(NtfsUsnPageStatus.Unavailable, fromNextUsn, null);
        using var handle = JournalDevice.OpenReadOnlyVolume(volumePath, overlapped: true);
        if (handle.IsInvalid)
            return new NtfsUsnPage(NtfsUsnPageStatus.Unavailable, fromNextUsn, Marshal.GetLastWin32Error());
        var buffer = ArrayPool<byte>.Shared.Rent(pageBufferBytes);
        try
        {
            var (error, returned) = await ReadPageNativeAsync(handle, journalId, fromNextUsn, waitForChange, buffer, ct);
            if (error == ErrorInvalidUserBuffer)
                (error, returned) = await ReadPageNativeAsync(handle, journalId, fromNextUsn, waitForChange, buffer, ct);
            if (error != 0) return ClassifyPageFailure(rootPath, journalId, fromNextUsn, error);
            return Decode(buffer.AsSpan(0,returned),fromNextUsn,throughNextUsn);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Decode exactly the returned bytes; failed pages expose no records or progress.</summary>
    public static NtfsUsnPage Decode(ReadOnlySpan<byte> buffer,ulong start,ulong? end)
    {
        NtfsUsnPage Failed(NtfsUsnPageStatus status) => new(status,start,null);
        if (buffer.Length<sizeof(ulong)) return Failed(NtfsUsnPageStatus.Unavailable);
        var continuation=BinaryPrimitives.ReadUInt64LittleEndian(buffer);
        var data=buffer[sizeof(ulong)..];
        var records=new List<UsnRecord>();
        var consumed=start;
        if (data.IsEmpty)
        {
            if (continuation<start) return Failed(NtfsUsnPageStatus.NoProgress);
            consumed=Math.Min(continuation,end ?? continuation);
            if (end!=null && consumed<end && consumed==start) return Failed(NtfsUsnPageStatus.NoProgress);
            return new(NtfsUsnPageStatus.Complete,consumed,null,records);
        }
        while (!data.IsEmpty)
        {
            var failure=TryReadRecord(ref data,ref consumed,start,end,continuation,records);
            if (failure.HasValue) return Failed(failure.Value);
        }
        return new(NtfsUsnPageStatus.Complete,consumed,null,records);
    }

    private static NtfsUsnPageStatus? TryReadRecord(ref ReadOnlySpan<byte> data,ref ulong consumed,ulong start,ulong? end,
        ulong continuation,List<UsnRecord> records)
    {
        // winioctl.h USN_RECORD_COMMON_HEADER: RecordLength, MajorVersion, MinorVersion.
        if (data.Length>=sizeof(uint)+sizeof(ushort)+sizeof(ushort) && BinaryPrimitives.ReadUInt16LittleEndian(data[MajorVersionOffset..])!=UsnRecordVersion2) return NtfsUsnPageStatus.UnsupportedRecord;
        if (data.Length < UsnRecordHeaderBytes) return NtfsUsnPageStatus.InvalidRecord;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (length < UsnRecordHeaderBytes || length > (uint)data.Length) return NtfsUsnPageStatus.InvalidRecord;
        var rest = data[(int)length..];
        if (!rest.IsEmpty && rest.Length < UsnRecordHeaderBytes) return NtfsUsnPageStatus.InvalidRecord;
        if (!rest.IsEmpty && BinaryPrimitives.ReadUInt16LittleEndian(rest[MajorVersionOffset..])!=UsnRecordVersion2) return NtfsUsnPageStatus.UnsupportedRecord;
        var boundary = rest.IsEmpty ? continuation : BinaryPrimitives.ReadUInt64LittleEndian(rest[UsnOffset..]);
        if (boundary <= consumed) return NtfsUsnPageStatus.NoProgress;
        var usn = BinaryPrimitives.ReadUInt64LittleEndian(data[UsnOffset..]);
        if (usn>=boundary) return NtfsUsnPageStatus.InvalidRecord;
        // A finite end taken from the native query can sit in the padding before the next journal page, so the
        // next record's USN may pass it. This record's own start and returned length decide; the returned V2 length
        // is never longer than the stored record, so a record before such an end is never left behind.
        if (end is not null && usn >= end.Value)
        {
            // No record starts before the finite end: the covered range is padding, so coverage reaches it.
            consumed = end.Value;
            data=default;
            return null;
        }
        if (end is not null && length > end.Value-usn) return NtfsUsnPageStatus.InvalidRecord;
        var nameLength=BinaryPrimitives.ReadUInt16LittleEndian(data[NameLengthOffset..]);
        var nameOffset=BinaryPrimitives.ReadUInt16LittleEndian(data[NameStartOffset..]);
        if ((nameLength & 1)!=0 || (nameLength!=0 && (nameOffset<UsnRecordHeaderBytes || nameOffset+nameLength>length))) return NtfsUsnPageStatus.InvalidRecord;
        if (usn>=start) records.Add(new(BinaryPrimitives.ReadUInt64LittleEndian(data[FileIdOffset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[ParentIdOffset..]),usn,BinaryPrimitives.ReadUInt32LittleEndian(data[ReasonOffset..]),
            (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(data[FileAttributesOffset..]),
            nameLength==0 ? null : Encoding.Unicode.GetString(data.Slice(nameOffset,nameLength))));
        consumed = end is not null && boundary > end.Value ? end.Value : boundary;
        data = rest;
        return null;
    }

    private static async Task<(int Error, int Returned)> ReadPageNativeAsync(SafeFileHandle volume, ulong journalId, ulong startUsn, bool waitForChange,
        byte[] output, CancellationToken ct)
    {
        var input = BuildReadJournalInput(startUsn, journalId, waitForChange);
        var page = await JournalDevice.ReadPageAsync(volume, FsctlReadUsnJournal, input, output, ct);
        return (page.Error is ErrorAccessDenied or ErrorInvalidFunction)
            ? await JournalDevice.ReadPageAsync(volume, FsctlReadUnprivilegedUsnJournal, input, output, ct) : page;
    }

    private static NtfsUsnPage ClassifyPageFailure(string rootPath, ulong journalId, ulong fromNextUsn, int error)
    {
        var status = error switch
        {
            ErrorJournalEntryDeleted => NtfsUsnPageStatus.HistoryLost,
            ErrorInvalidParameter or ErrorJournalDeleteInProgress or ErrorJournalNotActive =>
                ClassifyJournalState(rootPath, journalId, fromNextUsn),
            _ => NtfsUsnPageStatus.Unavailable
        };
        return new NtfsUsnPage(status, fromNextUsn, error);
    }

    private static NtfsUsnPageStatus ClassifyJournalState(string rootPath, ulong journalId, ulong fromNextUsn)
    {
        if (!JournalDevice.TryQueryJournalState(rootPath,out var state,out _))
            return NtfsUsnPageStatus.Unavailable;
        if (state.JournalId != journalId) return NtfsUsnPageStatus.JournalChanged;
        return fromNextUsn < Math.Max(state.FirstUsn,state.LowestValidUsn) || fromNextUsn>state.NextUsn ? NtfsUsnPageStatus.HistoryLost : NtfsUsnPageStatus.Unavailable;
    }

    private static byte[] BuildReadJournalInput(ulong startUsn, ulong journalId, bool waitForChange)
    {
        const ulong firstAvailableByte = 1; // winioctl.h READ_USN_JOURNAL_DATA_V0.BytesToWaitFor: wake on the first available byte.
        var input = new byte[ReadJournalDataBytes];
        BinaryPrimitives.WriteUInt64LittleEndian(input, startUsn);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(ReasonMaskOffset), uint.MaxValue);
        // Native Timeout is not a deadline; it only bounds the wait for BytesToWaitFor record bytes.
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(RecordWaitOffset), waitForChange ? ulong.MaxValue : 0);
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(BytesToWaitForOffset), waitForChange ? firstAvailableByte : 0);
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(RequestJournalIdOffset), journalId);
        return input;
    }
}
