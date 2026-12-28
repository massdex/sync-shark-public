using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

/// <summary>Cuts a run log into the compressed pieces of the device history, and unpacks one. Pieces unpacked and joined in the order of their numbers are the log
/// without the lines that Activity never shows.</summary>
internal static class ActivityPieces
{
    /// <summary>One piece: its number, its gzip file, and the time of the last line, of any kind, that begins before its stretch of the log ends.
    /// It is held whole, because its lines begin in one stretch: they are no longer than that stretch and the rest of the last line.</summary>
    internal readonly record struct Piece(int Number, byte[] Content, DateTimeOffset Written);

    // A gzip file of no bytes (RFC 1952, with the empty final block of RFC 1951): .NET writes nothing at all when it gets no bytes.
    private static readonly byte[] NoLines = [0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0xFF, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>The pieces of a log from the given number on. A piece without lines comes only once a later one has some.</summary>
    internal static async IAsyncEnumerable<Piece> CutAsync(string path, int first, EngineSettings settings, [EnumeratorCancellation] CancellationToken ct,
        IReadOnlyDictionary<int, RemoteFacts>? listed = null, DateTimeOffset oldest = default, long? end = null)
    {
        // Earlier listed pieces cannot change. Start at the first gap, or the last piece if there is none.
        var last = listed?.Keys.DefaultIfEmpty().Max() ?? 0;
        while (first < last && listed!.ContainsKey(first)) first++;
        List<Piece> empty = [];
        await foreach (var (number, lines, written) in StretchesAsync(path, first, settings, end, ct))
        {
            if (written < oldest || number < last && listed!.ContainsKey(number)) continue;
            if (lines.Length == 0)
            {
                empty.Add(new(number, NoLines, written));
                continue;
            }
            foreach (var piece in empty) yield return piece;
            empty.Clear();
            yield return new(number, Packed(lines), written);
        }
    }

    /// <summary>Unpacks a piece into an empty stage and leaves the stage at its start; a damaged one throws <see cref="InvalidDataException"/>.</summary>
    internal static async Task UnpackAsync(Stream content, Stream lines, CancellationToken ct)
    {
        if (content.Length < NoLines.Length) throw new InvalidDataException();
        var length = new byte[sizeof(uint)];
        content.Position = content.Length - length.Length;
        await content.ReadExactlyAsync(length, ct);
        content.Position = 0;
        await using (var unpacked = new GZipStream(content, CompressionMode.Decompress, leaveOpen: true)) await unpacked.CopyToAsync(lines, ct);
        // A gzip file ends with the length of what it holds (RFC 1952). .NET does not report a file that is cut off.
        if (BinaryPrimitives.ReadUInt32LittleEndian(length) != (uint)lines.Length) throw new InvalidDataException();
        lines.Position = 0;
    }

    // The shown lines that begin in each stretch, byte for byte.
    private static async IAsyncEnumerable<(int Number, byte[] Lines, DateTimeOffset Written)> StretchesAsync(string path, int first, EngineSettings settings, long? end,
        [EnumeratorCancellation] CancellationToken ct)
    {
        long stretch = settings.DeviceHistoryPieceBytes;
        // From one byte before the stretch, the first record is always the rest of a line that begins earlier, even if only its line end.
        bool rest = first > 0;
        long from = rest ? first * stretch - 1 : 0;
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, settings.LogReadBufferBytes, true);
        var length = end ?? source.Length;
        if (from >= length) yield break;
        // Until a line with a time is met, the file's own time stands in; it is never earlier, so no period leaves the piece out.
        DateTimeOffset written = File.GetLastWriteTimeUtc(path);
        var number = first;
        using var lines = new MemoryStream();
        await foreach (var record in new LogFiles().Positioned(path, from, length, settings.LogReadBufferBytes, ct))
        {
            var start = from;
            from = record.Position;
            if (rest)
            {
                rest = false;
                continue;
            }
            var line = new byte[from - start];
            source.Position = start;
            await source.ReadExactlyAsync(line, ct);
            if (line[^1] != (byte)'\n') break; // Still being written.
            for (; number < start / stretch; number++)
            {
                yield return (number, lines.ToArray(), written);
                lines.SetLength(0);
            }
            var parsed = RunEvent.TryParseStored(record.Text, out var at, out var item);
            if (parsed) written = at;
            if (!parsed || Shown(item)) lines.Write(line);
        }
        yield return (number, lines.ToArray(), written);
    }

    private static bool Shown(RunEvent item)
    {
        try { return ActivityMatch.Shown(ActivityFilter.AllActivity, item.Kind, RunHistory.Read(item) != null, statusFailure: false); }
        catch (Exception e) when (e is FormatException or JsonException) { return true; } // Activity reports a damaged run line.
    }

    private static byte[] Packed(byte[] lines)
    {
        using var content = new MemoryStream();
        using (var pack = new GZipStream(content, CompressionLevel.Optimal)) pack.Write(lines);
        return content.ToArray();
    }
}
