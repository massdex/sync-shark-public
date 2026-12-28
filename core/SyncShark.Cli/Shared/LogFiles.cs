using System.Globalization;
using SyncShark.Core.Contracts;
using System.Buffers;
using System.ComponentModel;
using System.Text;

namespace SyncShark.Cli.Shared;

/// <summary>Owns process and run log file I/O, including the shared append and bounded export.</summary>
// One type: every reader, writer, export and removal of a log goes through the one file-name grammar and one tear format here, so no second log I/O type exists.
public sealed class LogFiles : ILogFiles, ILog, IDisposable
{
    /// <summary>Outcome and operation for a navigation request, before the destination opens.</summary>
    public static readonly string Requested = LogLine.Requested, Navigate = nameof(Navigate);
    internal static readonly string Stopped = LogLine.Stopped, Unconfirmed = Api.ApiResult.Unknown;
    /// <summary>Records an operation in progress with its optional pair in the detail field.</summary>
    public static void Start(string operation, string pair = "") => Result(operation, LogLine.InProgressOutcome, detail:pair);
    /// <summary>Records the operation totals and why the set stopped, if it did not finish.</summary>
    public static void Summary(string operation,long done,long failed,string? stop = null,long unknown = 0,long cancelled = 0) =>
        Result(operation,stop ?? LogLine.EndedOutcome,detail:LogLine.OperationCounts(done, failed, unknown, cancelled));
    internal static string ExportName => "SyncShark-" + ResourceNames.NewId() + ".txt";
    internal static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads, KnownFolders.h
    /// <summary>Writes an outcome to the open process log, not to a pair run.</summary>
    public static void Result(string operation, string outcome, string path = "", string detail = "") =>
        LogLine.Result(App, operation, outcome, path, detail);
    /// <summary>Writes the text of a failure and of its causes to the log and returns our wording for the user.</summary>
    public static string Report(string operation, Exception error)
    {
        LogLine.Result(App, operation, error.GetType().Name, error: error);
        return Ours(error) ? error.Message : Core.Contracts.Text.Get(TextKey.RequestFailed);
    }
    // .NET and Windows word their failures for programmers; ours is a text that our code wrote.
    // The thrower tells .NET apart: its assemblies are strong-named and ours are not. An exception that nothing threw, as WPF hands over for a video, has none.
    // Our code can also throw a failure with the text Windows gives its code, or with none, which .NET then fills in.
    internal static bool Ours(Exception error) => error.TargetSite?.Module.Assembly.GetName().GetPublicKeyToken() is { Length: 0 }
        && error.Message != new Win32Exception(error is Win32Exception native ? native.NativeErrorCode : error.HResult & ushort.MaxValue).Message
        && error.Message != (error.GetType().GetConstructor(Type.EmptyTypes)?.Invoke(null) as Exception)?.Message;
    private readonly ILogFiles? files;
    private readonly string? path;
    private readonly int bufferCharacters;
    private TextWriter? writer;
    private bool partial, disposed;
    private long offset;
    /// <inheritdoc/>
    public Exception? LastFailure { get; private set; }
    internal long Position => offset;
    internal bool Available => writer != null;
    internal static LogFiles? App { get; private set; }
    internal static LogFiles OpenApp(string root, int buffer = default) => App ??= new(new LogFiles(), NewAppLog(root), buffer, lazy:true);
    /// <summary>A new log for one start of a program. The host deletes it with the others once it is old.</summary>
    internal static string NewAppLog(string root) => Path.Combine(ResourceNames.LogDirectory(root), ResourceNames.LogFileName(ResourceNames.NewId()));

    /// <summary>Provides file services without opening a stream.</summary>
    public LogFiles() { }
    internal LogFiles(ILogFiles files, string path, int bufferCharacters, bool lazy = false)
    {
        this.files = files; this.path = path; this.bufferCharacters = bufferCharacters;
        if (lazy) return;
        try {
            writer = files.Open(path, bufferCharacters);
            if (writer is StreamWriter stream) offset = stream.BaseStream.Position;
        } catch (Exception e) when (LogFailure(e)) { }
    }

    private static bool LogFailure(Exception e) => e is IOException or UnauthorizedAccessException or ObjectDisposedException;

    void ILog.Line(string text) { lock (this) if (!disposed && files != null) Append(text); }
    // The first line goes into an empty file together with the record, so no failed write can leave a log that has records but not this line.
    internal (DateTimeOffset At, long Start) Append(string text, string? first = null)
    {
        var before = offset; var recordStart = before; var at = DateTimeOffset.UtcNow;
        try {
            writer ??= files!.Open(path!, bufferCharacters);
            var record = at.ToString(LogLine.TimestampFormat, CultureInfo.InvariantCulture) + LogLine.FieldSeparator + text;
            if (partial && (writer is not StreamWriter reopened || reopened.BaseStream.Position != offset)) {
                // Extra columns make even a torn final field unreadable as a complete event.
                var separator = LogLine.TearMarker + writer.NewLine;
                recordStart = writer is StreamWriter streamAt ? streamAt.BaseStream.Position + Encoding.UTF8.GetByteCount(separator) : before;
                record = separator + record;
            }
            if (first != null && writer is StreamWriter { BaseStream.Position: 0 }) {
                first = at.ToString(LogLine.TimestampFormat, CultureInfo.InvariantCulture) + LogLine.FieldSeparator + first + writer.NewLine;
                recordStart = Encoding.UTF8.GetByteCount(first);
                record = first + record;
            }
            writer.WriteLine(record);
            writer.Flush();
            offset = writer is StreamWriter stream ? stream.BaseStream.Position :
                offset + Encoding.UTF8.GetByteCount(record) + Encoding.UTF8.GetByteCount(writer.NewLine);
            partial = false;
            LastFailure = null;
        } catch (Exception e) when (LogFailure(e)) {
            LastFailure = e;
            if (writer != null) { partial = true; CloseWriter(); }
        }
        return (at, recordStart);
    }
    /// <inheritdoc/>
    public void Dispose() { lock (this) { disposed = true; CloseWriter(); if (App == this) App = null; } }
    private void CloseWriter()
    {
        try { writer?.Dispose(); } catch (Exception e) when (LogFailure(e)) { }
        writer = null;
    }

    /// <summary>Appends UTF-8 with the supplied character buffer; creates the logs folder when absent.</summary>
    public TextWriter Open(string path, int bufferCharacters)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var file = Output(path, FileMode.Append, FileShare.Read);
        try { return bufferCharacters == default ? new StreamWriter(file) : new StreamWriter(file, new UTF8Encoding(false), bufferCharacters); }
        catch { file.Dispose(); throw; }
    }
    private static FileStream Output(string path, FileMode mode, FileShare share) => new(path, new FileStreamOptions { Mode=mode, Access=FileAccess.Write, Share=share, Options=mode == FileMode.CreateNew ? FileOptions.Asynchronous : FileOptions.None });

    /// <summary>Copies every retained log under the app data root into one new file in the given folder and returns its path.</summary>
    internal static async Task<string> ExportToAsync(string root, string downloads, int bufferBytes, CancellationToken ct)
    {
        var path = Path.Combine(downloads, ExportName);
        await ExportAsync(ResourceNames.LogDirectory(root), path, bufferBytes, ct);
        return path;
    }
    internal static async Task ExportAsync(string folder, string destination, int bufferBytes, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferBytes);
        ct.ThrowIfCancellationRequested();
        await using var output = Output(destination, FileMode.CreateNew, FileShare.None);
        var buffer = new byte[bufferBytes];
        IEnumerator<string> paths;
        try { paths = Directory.EnumerateFiles(folder, ResourceNames.LogPattern).GetEnumerator(); }
        catch (DirectoryNotFoundException) { return; } // No operation has created the lazy log directory yet.
        using var entries = paths;
        while (entries.MoveNext()) {
            var path = entries.Current;
            if (LogId(path, out _) == null) continue;
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferBytes, true);
            var remaining = source.Length;
            await output.WriteAsync(Encoding.UTF8.GetBytes(Environment.NewLine + Path.GetFileName(path) + Environment.NewLine), ct);
            while (remaining > 0) {
                var chunk = buffer.AsMemory(..(int)Math.Min(buffer.Length, remaining));
                await source.ReadExactlyAsync(chunk, ct);
                await output.WriteAsync(chunk, ct);
                remaining -= chunk.Length;
            }
        }
        await output.FlushAsync(ct);
    }

    /// <summary>Resolves one exact pair/run log through the owned file-name grammar and a containment check, or
    /// returns null when an id is empty or cannot be a file name. No directory is created.</summary>
    public string? Resolve(string folder, string pairId, string runId)
    {
        if (pairId.Length == 0 || runId.Length == 0) return null;
        var invalid = Path.GetInvalidFileNameChars();
        if (pairId.IndexOfAny(invalid) >= 0 || runId.IndexOfAny(invalid) >= 0) return null;
        var name = ResourceNames.LogFileName(pairId + ResourceNames.LogNameSeparator + runId);
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var full = Path.GetFullPath(Path.Combine(directory, name));
        return string.Equals(Path.GetDirectoryName(full), directory, StringComparison.Ordinal) &&
            string.Equals(Path.GetFileName(full), name, StringComparison.Ordinal)
            ? full : null;
    }

    /// <inheritdoc/>
    public long Length(string path) => new FileInfo(path).Length;

    /// <inheritdoc/>
    public async IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int bufferBytes, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var row in Positioned(path,start,end,bufferBytes,ct)) yield return (row.Text,row.WellFormed);
    }
    internal readonly record struct Record(string? Text, bool WellFormed, long Position, bool Oversized = false)
    {
        public void Deconstruct(out string? text, out bool valid, out long position) => (text, valid, position) = (Text, WellFormed, Position);
    }
    // A canonical field can use a six-byte Unicode escape for a single decoded character.
    private const int ReplyRecordBudget = PipeFrame.MaximumPayload * LogLine.LongestFieldEscape;
    private static async Task<bool> MarkedOversize(FileStream stream, long end, CancellationToken ct)
    {
        var saved = stream.Position;
        int length = (int)Math.Min(end, TearMarkerBytes.Length + 2);
        var suffix = new byte[length];
        stream.Position = end - length;
        await stream.ReadExactlyAsync(suffix, ct);
        stream.Position = saved;
        return suffix.AsSpan(0, length - 1).TrimEnd((byte)'\r').EndsWith(TearMarkerBytes);
    }
    internal async IAsyncEnumerable<Record> Positioned(string path, long start, long end, int bufferBytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool bounded = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferBytes);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferBytes, true);
        await foreach (var record in Positioned(stream, start, end, bufferBytes, ct, bounded)) yield return record;
    }
    internal static async IAsyncEnumerable<Record> Positioned(FileStream stream, long start, long end, int bufferBytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool bounded)
    {
        var bytes = new byte[bufferBytes];
        if (bounded && start > 0 && !await FollowsLineEnd(stream, start, bytes, ct))
        {
            yield return new(null, false, start);
            yield break;
        }
        stream.Position = start;
        bool oversized = false, first = start == 0;
        var pending = new ArrayBufferWriter<byte>();
        while (stream.Position < end)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, end - stream.Position)), ct);
            if (read == 0) throw new EndOfStreamException();
            for (int at = 0; at < read;)
            {
                ct.ThrowIfCancellationRequested();
                int nl = Array.IndexOf(bytes, NewLineByte, at, read - at);
                int stop = nl < 0 ? read : nl;
                oversized |= bounded && stop - at > ReplyRecordBudget - pending.WrittenCount;
                if (!oversized) pending.Write(bytes.AsSpan(at, stop - at));
                if (nl < 0) break;
                // A marked tear advances the byte cursor but has no event text, even if its UTF-8 was cut mid-character.
                var next = stream.Position - read + nl + 1;
                var row = oversized ? new Record(null, true, next, !await MarkedOversize(stream, next, ct)) : Decoded(pending.WrittenSpan, first, next);
                first = false;
                oversized = false;
                pending.Clear();
                at = nl + 1;
                yield return row;
            }
        }
        if (pending.WrittenCount != 0) yield return new(null, false, stream.Position);
    }
    private static async Task<bool> FollowsLineEnd(FileStream stream, long start, byte[] bytes, CancellationToken ct)
    {
        stream.Position = start - 1;
        await stream.ReadExactlyAsync(bytes.AsMemory(0, 1), ct);
        return bytes[0] == NewLineByte;
    }
    internal static async Task<string?> Original(FileStream source, long start, long end, CancellationToken ct)
    {
        var bytes = new byte[checked((int)(end - start))];
        source.Position = start;
        await source.ReadExactlyAsync(bytes, ct);
        if (bytes[^1] != NewLineByte || bytes.AsSpan(..^1).Contains(NewLineByte)) return null;
        return Decode(bytes.AsSpan(..^1), start == 0).Text;
    }

    private static Record Decoded(ReadOnlySpan<byte> bytes, bool first, long position)
    {
        var (text, ok) = Decode(bytes, first);
        return new(text, ok, position);
    }
    private static (string? Text, bool Valid) Decode(ReadOnlySpan<byte> bytes, bool first)
    {
        if (bytes.TrimEnd((byte)'\r').EndsWith(TearMarkerBytes)) return (null, true);
        return TryDecode(bytes, first && bytes.StartsWith(Utf8Preamble) ? Utf8Preamble.Length : 0, out var text) ? (text, true) : (null, false);
    }

    // One backward scan owns block reads, reversed record reassembly and tear/oversize marking over one buffer; helpers would pass that state in and out.
    internal async IAsyncEnumerable<Record> Backward(string path, long before, int bufferBytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var stream = ReadLog(path);
        var block = new byte[bufferBytes];
        var pending = new ArrayBufferWriter<byte>();
        bool incomplete = false, oversized = false;
        long recordEnd = before;
        for (long right = before; right > 0;)
        {
            int count = (int)Math.Min(block.Length, right);
            stream.Position = right - count;
            await stream.ReadExactlyAsync(block.AsMemory(0, count), ct);
            int end = count;
            if (right == before)
            {
                if (block[end - 1] == NewLineByte) end--;
                else
                {
                    yield return new(null, false, before);
                    incomplete = true;
                }
            }
            right -= count;
            while (end > 0 || (end == 0 && right == 0))
            {
                ct.ThrowIfCancellationRequested();
                int nl = end == 0 ? -1 : Array.LastIndexOf(block, NewLineByte, end - 1, end);
                int length = end - nl - 1;
                bool complete = nl >= 0 || right == 0;
                var start = right + nl + 1;
                oversized |= length > ReplyRecordBudget - pending.WrittenCount;
                if (oversized && !incomplete)
                {
                    if (!complete) break;
                    yield return new(null, true, start, !await MarkedOversize(stream, recordEnd, ct));
                    pending.Clear();
                    oversized = false;
                    recordEnd = start;
                    end = nl;
                    continue;
                }
                (string? Text, bool Valid) row;
                if (incomplete)
                {
                    if (!complete) break;
                    row = (null, false);
                    incomplete = oversized = false;
                }
                else if (complete && pending.WrittenCount == 0) row = Decode(block.AsSpan(nl + 1, length), right + nl + 1 == 0);
                else
                {
                    Array.Reverse(block, nl + 1, length);
                    pending.Write(block.AsSpan(nl + 1, length));
                    if (!complete) break;
                    var record = pending.WrittenMemory.ToArray();
                    Array.Reverse(record);
                    row = Decode(record, right + nl + 1 == 0);
                    pending.Clear();
                }
                yield return new(row.Text, row.Valid, start);
                recordEnd = start;
                end = nl;
            }
        }
    }
    internal IEnumerable<(string Id,FileInfo File)> Retained(string folder,string pair) =>
        Kept(folder,pair+ResourceNames.LogNameSeparator+ResourceNames.LogPattern).Where(log => log.Pair == pair).Select(log => (log.Id,log.File));
    /// <summary>Every run log in the folder, also of pairs that are gone.</summary>
    internal static IEnumerable<(string Pair,string Id,FileInfo File)> Kept(string folder,string pattern = ResourceNames.LogPattern) {
        var root = new DirectoryInfo(folder); if (!root.Exists) yield break;
        foreach (var file in root.EnumerateFiles(pattern)) {
            if (LogId(file.Name, out var pair) is {} id && pair != null) yield return (pair,id,file);
        }
    }
    internal async Task<(Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string folder,string pair,int buffer,CancellationToken ct) {
        Api.RepairSpan? latest = null; DateTimeOffset? success = null; bool complete = true;
        try {
            foreach (var (id,file) in Retained(folder,pair)) {
                long from = 0; (long Position, DateTimeOffset Time)? start = null;
                try {
                    await foreach (var (line,valid,next) in Positioned(file.FullName,0,file.Length,buffer,ct)) {
                        var position = from; from = next;
                        // shortcut: a tear may hide a Repair boundary; recover its span only after a fresh start.
                        if (valid && line == null) { start = null; continue; }
                        if (!valid || !RunEvent.TryParseStored(line,out var at,out var evt)) { complete = false; start = null; }
                        else if (evt.FullRepair) {
                            if (evt.Outcome == LogLine.InProgressOutcome) start = (position,at);
                            if (evt.Outcome == LogLine.EndedOutcome) {
                                if (start is {} marker && (latest == null || at >= latest.EndTime)) latest = new(id,marker.Position,next,at,evt.RepairEnd,marker.Time);
                                if (evt.SuccessfulRepairEnd && (success == null || at > success)) success = at;
                                start = null;
                            }
                        }
                    }
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
        return (latest,success,complete);
    }

    private static readonly byte[] TearMarkerBytes = Encoding.UTF8.GetBytes(LogLine.TearMarker);
    private const byte NewLineByte = (byte)'\n';
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    // The platform's own UTF-8 preamble, skipped once at the start of a stored log; the writer never emits one.
    private static readonly byte[] Utf8Preamble = Encoding.UTF8.GetPreamble();

    private static bool TryDecode(ReadOnlySpan<byte> pending, int start, out string text)
    {
        var count = pending.Length - start;
        if (count > 0 && pending[^1] == (byte)'\r') count--;
        try
        {
            text = StrictUtf8.GetString(pending.Slice(start, count));
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    internal static FileStream ReadLog(string path) => new(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete,1,true);

#if WINDOWS
    // BY_HANDLE_FILE_INFORMATION (minwinbase.h): creation, last write, volume, length, links and NTFS file index.
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        [System.Runtime.InteropServices.Out] uint[] info);
    internal static (uint Volume,ulong Id,long Created,long Length,long Written) Stamp(FileStream file,bool copy=false) {
        var info=new uint[13];
        if(!GetFileInformationByHandle(file.SafeFileHandle,info)) throw new IOException(null,new System.ComponentModel.Win32Exception());
        if(copy && (info[10]!=1 || ((FileAttributes)info[0] & FileAttributes.ReparsePoint)!=0)) throw new InvalidDataException();
        static ulong Join(uint high,uint low) => ((ulong)high<<32)|low;
        return (info[7],Join(info[11],info[12]),(long)Join(info[2],info[1]),checked((long)Join(info[8],info[9])),(long)Join(info[6],info[5]));
    }
#else
    // Logs are private, append-only and named by run. The volume number can change at a restart and not every file system keeps a creation time; both stay zero.
    internal static (uint Volume,ulong Id,long Created,long Length,long Written) Stamp(FileStream file,bool copy=false) {
        var error=StatxMetadata.Read(file.SafeFileHandle,out var stat);
        if(error!=0) throw new IOException(null,new System.ComponentModel.Win32Exception(error));
        if(!stat.HasIdentity || !stat.HasFileData || copy && stat.Links!=1) throw new InvalidDataException();
        return (default,(ulong)stat.Inode,default,stat.Length,checked(stat.Modified*TimeSpan.TicksPerSecond*TimeSpan.NanosecondsPerTick+stat.ModifiedNanos));
    }
#endif
    internal static FileStream ActivityCopy(string path,bool replace) {
        var copy=path+ResourceNames.ActivitySuffix;
        if (replace) File.Delete(copy);
        else {
            try { if ((File.GetAttributes(copy)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException(); }
            catch (FileNotFoundException) { }
        }
        return new(copy,replace?FileMode.CreateNew:FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read|FileShare.Delete,1,true);
    }
    internal static bool Owned(string path) => LogId(path, out var pair) != null && pair != null;
    // Older pairs kept their original alphanumeric ids.
    internal static bool IsPairId(string id) => id.Length != 0 && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));
    // Process logs have no pair.
    private static string? LogId(string path, out string? pair) {
        var ids = Path.GetFileNameWithoutExtension(path).Split(ResourceNames.LogNameSeparator);
        pair = ids.Length == 1 ? null : ids[0];
        if (pair != null && (ids.Length != 2 || !IsPairId(pair))) return null;
        var id = ids[^1];
        return path.EndsWith(ResourceNames.LogExtension,StringComparison.OrdinalIgnoreCase) && id.Length == ResourceNames.IdLength &&
            Guid.TryParseExact(id,ResourceNames.IdFormat,out _) ? id : null;
    }

    /// <summary>Deletes the engine's run logs (files with the log extension directly in the folder, not recursive)
    /// whose last write is older than the retention period. Reports each failure and continues with other logs. A missing folder prunes nothing.</summary>
    public void Prune(string folder, TimeSpan olderThan, DateTimeOffset now, Action<Exception> report, ILog? logSink = null)
    {
        var logs = new DirectoryInfo(folder);
        try
        {
            foreach (var log in logs.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (log.Name.EndsWith(ResourceNames.ActivitySuffix,StringComparison.Ordinal)) {
                        var source=log.FullName[..^ResourceNames.ActivitySuffix.Length];
                        if (!Owned(source)) continue;
                        try { File.GetAttributes(source); }
                        catch (FileNotFoundException) { log.Delete(); }
                    } else if (log.Name.EndsWith(ResourceNames.LogExtension,OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && now.UtcDateTime - log.LastWriteTimeUtc > olderThan) {
                        log.Delete();
                        if (Owned(log.Name)) File.Delete(log.FullName+ResourceNames.ActivitySuffix);
                        logSink.Result(nameof(Prune), nameof(File.Delete), log.Name);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (logSink == null) report(error); else logSink.Result(nameof(Prune), error.GetType().Name, log.Name);
                }
            }
        }
        catch (DirectoryNotFoundException) { } // The lazy log directory does not yet exist.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            report(error);
        }
    }
}
