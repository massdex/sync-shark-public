using System.Buffers.Binary;
using System.Text;
using SyncShark.Core.LocalFeed;
using Status = SyncShark.Core.LocalFeed.NtfsUsnPageStatus;
namespace SyncShark.Core.Tests.LocalFeed;

/// <summary>Checks how local failures are classified: the LocalErrors adapter and the change-record decoder.</summary>
public static class LocalErrorsChecks
{
    private const ulong Start = 1000;

    /// <summary>Runs the checks.</summary>
    public static Task Run()
    {
        var wrong = EmptyPages().Concat(FailedPages()).ToArray();
        Check.Require(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
        ReadPages();
        var locked=new System.ComponentModel.Win32Exception(32); var denied=new UnauthorizedAccessException();
        Check.Require(LocalErrors.IsFileFailure(locked) && !LocalErrors.IsManagedIoFailure(locked) && LocalErrors.IsManagedIoFailure(denied),"Native and managed failure families conflated");
        Check.Require(LocalErrors.Cause(new IOException("locked",locked),TextKey.ReadLocalFailed)==TextKey.FailLocalInUse && LocalErrors.Cause(new System.ComponentModel.Win32Exception(112),TextKey.ReadLocalFailed)==TextKey.FailLocalNoSpace,"Native cause lost");
        Check.Require(LocalErrors.RootReadCause(denied)==TextKey.RootLocalAccessDenied && LocalErrors.RootReadCause(new ChangedUnderneathException("root"))==TextKey.RootLocalIdentityChanged && LocalErrors.RootReadCause(new ArgumentException()) is null,"Root-read cause lost");
        Check.Require(LocalErrors.RootReadCause(new DirectoryNotFoundException())==TextKey.LocalRootMissing && LocalErrors.RootReadCause(new System.ComponentModel.Win32Exception(2))==TextKey.LocalRootMissing,"A missing root was not classified as missing");
        return Task.CompletedTask;
    }

    // winioctl.h USN_RECORD_V2: RecordLength 0, MajorVersion 4, FileReferenceNumber 8, ParentFileReferenceNumber 16, Usn 24,
    // Reason 40, FileAttributes 52, FileNameLength 56, FileNameOffset 58, FileName 60; records are 8-byte aligned.
    private static byte[] Record(ulong usn, string name = "ab")
    {
        var record = new byte[(60 + name.Length * 2 + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)record.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), 11);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), 22);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(24), usn);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(40), 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(52), (uint)FileAttributes.Directory);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(56), (ushort)(name.Length * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(58), 60);
        Encoding.Unicode.GetBytes(name, record.AsSpan(60));
        return record;
    }
    private static byte[] With(byte[] record, int offset, ushort value) { BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(offset), value); return record; }
    // FSCTL_READ_USN_JOURNAL returns the next USN, then the records.
    private static byte[] Page(ulong next, params byte[][] records) => [.. BitConverter.GetBytes(next), .. records.SelectMany(r => r)];

    private static IEnumerable<string> EmptyPages()
    {
        foreach (var (next, end, status, consumed) in new (ulong, ulong?, Status, ulong)[] {
            (Start - 1, null, Status.NoProgress, Start), (Start, Start + 1, Status.NoProgress, Start),
            (Start, null, Status.Complete, Start), (Start + 9, Start + 5, Status.Complete, Start + 5) })
        {
            var page = UsnJournal.Decode(Page(next), Start, end);
            if (page.Status != status || page.ConsumedNextUsn != consumed || (page.Records != null) != (status == Status.Complete))
                yield return $"An empty page to {next} within {end} was read as {page}";
        }
    }

    private static IEnumerable<string> FailedPages()
    {
        var good = Record(Start); var next = Start + (ulong)good.Length;
        foreach (var (what, bytes, end, status) in new (string, byte[], ulong?, Status)[] {
            ("page without a next USN", new byte[7], null, Status.Unavailable),
            ("record version 3", Page(next, With(Record(Start), 4, 3)), null, Status.UnsupportedRecord),
            ("second record version 3", Page(next * 2, good, With(Record(next), 4, 3)), null, Status.UnsupportedRecord),
            ("header cut short", Page(next, good[..59]), null, Status.InvalidRecord),
            ("second header cut short", Page(next * 2, good, Record(next)[..59]), null, Status.InvalidRecord),
            ("length below the header", Page(next, With(Record(Start), 0, 59)), null, Status.InvalidRecord),
            ("length past the page", Page(next, With(Record(Start), 0, (ushort)(good.Length + 1))), null, Status.InvalidRecord),
            ("next USN at the start", Page(Start, good), null, Status.NoProgress),
            ("second record not further on", Page(next, good, Record(Start)), null, Status.NoProgress),
            ("USN at the next record", Page(next, Record(next)), null, Status.InvalidRecord),
            ("odd name length", Page(next, With(Record(Start), 56, 3)), null, Status.InvalidRecord),
            ("name inside the header", Page(next, With(Record(Start), 58, 59)), null, Status.InvalidRecord),
            ("name past the record", Page(next, With(Record(Start), 56, 12)), null, Status.InvalidRecord),
            ("record across the end", Page(next, good), next - 1, Status.InvalidRecord) })
        {
            var page = UsnJournal.Decode(bytes, Start, end);
            if (page is not { Records: null, NativeError: null } || page.Status != status || page.ConsumedNextUsn != Start)
                yield return $"{what}: expected {status} without records or progress, got {page}";
        }
    }

    private static void ReadPages()
    {
        var first = Record(Start); var second = Start + (ulong)first.Length; var next = second + 64;
        var page = UsnJournal.Decode(Page(next, first, Record(second, "")), Start, null);
        Check.Require(page.Records is [var named, var unnamed] && page.ConsumedNextUsn == next &&
            named == new UsnRecord(11, 22, Start, 0x100, FileAttributes.Directory, "ab") && unnamed == named with { Usn = second, Name = null },
            "Two records lost a field, their order or the next position");
        var older = UsnJournal.Decode(Page(next, Record(Start - 8)), Start, null);
        Check.Require(older.Records is [] && older.ConsumedNextUsn == next, "A record before the asked position was returned");
        // The end can lie in the padding before the next journal page: everything before it is read, nothing after it is taken.
        var padded = UsnJournal.Decode(Page(next, first, Record(second + 16)), Start, second + 8);
        Check.Require(padded.Records is [{ Usn: Start }] && padded.ConsumedNextUsn == second + 8, "An end in the padding did not finish the interval");
    }
}
