using System.Buffers;
using System.Text;

namespace SyncShark.Cli.Shared;

/// <summary>The only file I/O for run logs (section 4.7).</summary>
public sealed class LogFiles : ILogFiles
{
    /// <summary>Appends UTF-8 with the supplied character buffer; creates the logs folder when absent.</summary>
    public TextWriter Open(string path, int bufferCharacters)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        return new StreamWriter(path, append: true,
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: bufferCharacters);
    }

    /// <summary>Resolves one exact pair/run log through the owned file-name grammar and a containment check, or
    /// returns null when an id is empty or cannot be a file name. No directory is created.</summary>
    public string? Resolve(string folder, string pairId, string runId)
    {
        if (pairId.Length == 0 || runId.Length == 0) return null;
        var invalid = Path.GetInvalidFileNameChars();
        if (pairId.IndexOfAny(invalid) >= 0 || runId.IndexOfAny(invalid) >= 0) return null;
        var name = pairId + ResourceNames.LogNameSeparator + runId + ResourceNames.LogExtension;
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var full = Path.GetFullPath(Path.Combine(directory, name));
        return string.Equals(Path.GetDirectoryName(full), directory, StringComparison.Ordinal) &&
            string.Equals(Path.GetFileName(full), name, StringComparison.Ordinal)
            ? full : null;
    }

    public async IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int bufferBytes, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var row in Positioned(path,start,end,bufferBytes,ct)) yield return (row.Text,row.WellFormed);
    }
    internal async IAsyncEnumerable<(string? Text,bool WellFormed,long Position)> Positioned(string path,long start,long end,int bufferBytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
        ArgumentOutOfRangeException.ThrowIfNegative(start); ArgumentOutOfRangeException.ThrowIfLessThan(end, start); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferBytes);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferBytes, true);
        stream.Position = start; var first = start == 0; var pending = new ArrayBufferWriter<byte>(); var bytes = new byte[bufferBytes];
        while (stream.Position < end) {
            var read = await stream.ReadAsync(bytes.AsMemory(0,(int)Math.Min(bytes.Length,end-stream.Position)),ct); if (read == 0) break;
            for (int at = 0; at < read;) {
                ct.ThrowIfCancellationRequested(); int nl = Array.IndexOf(bytes,NewLineByte,at,read-at); int stop = nl < 0 ? read : nl;
                pending.Write(bytes.AsSpan(at, stop-at)); if (nl < 0) break;
                // A marked tear advances the byte cursor but has no event text, even if its UTF-8 was cut mid-character.
                string? text = null;
                bool ok = pending.WrittenSpan.TrimEnd((byte)'\r').EndsWith(TearMarkerBytes) ||
                    TryDecode(pending.WrittenSpan, first && IsByteOrderMark(pending.WrittenSpan) ? Utf8Preamble.Length : 0, out text);
                first = false; pending.Clear(); at = nl+1; yield return (ok ? text : null, ok,stream.Position-read+at);
            }
        }
        if (pending.WrittenCount != 0) yield return (null,false,stream.Position);
    }
    internal IEnumerable<(string Id,FileInfo File)> Retained(string folder,string pair) {
        var root = new DirectoryInfo(folder); if (!root.Exists) yield break;
        var prefix = pair+ResourceNames.LogNameSeparator;
        foreach (var file in root.EnumerateFiles(prefix+ResourceNames.LogPattern)) {
            var name = Path.GetFileNameWithoutExtension(file.Name);
            if (name.StartsWith(prefix,StringComparison.Ordinal) && Guid.TryParseExact(name[prefix.Length..],ResourceNames.IdFormat,out _)) yield return (name[prefix.Length..],file);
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
                                if (start is {} marker && (latest == null || at >= latest.EndTime)) latest = new(id,marker.Position,next,at,evt.SuccessfulRepairEnd,marker.Time);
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

    private static bool IsByteOrderMark(ReadOnlySpan<byte> pending) =>
        pending.Length >= Utf8Preamble.Length && pending[..Utf8Preamble.Length].SequenceEqual(Utf8Preamble);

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

    /// <summary>Deletes the engine's run logs (files with the log extension directly in the folder, not recursive)
    /// whose last write is older than the retention period. A missing folder prunes nothing.</summary>
    public void Prune(string folder, TimeSpan olderThan, DateTimeOffset now)
    {
        var logs = new DirectoryInfo(folder);
        if (!logs.Exists) return;
        try
        {
            foreach (var log in logs.EnumerateFiles(ResourceNames.LogPattern, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (now.UtcDateTime - log.LastWriteTimeUtc > olderThan) log.Delete();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A locked or unwritable log can be pruned by the next run.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The directory can disappear or become inaccessible while enumerating, too.
        }
    }
}
