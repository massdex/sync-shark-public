using SyncShark.Core.Act;

namespace SyncShark.Cases.Tests;

/// <summary>The note of a download by hand, on the device's own file system.</summary>
internal static class DownloadNoteCase
{
    // Notices a note that is missing or has another name while the piece is there, a lock that does not hold, and a note that stays after the download,
    // also when that ends by an error or a cancel.
    internal static async Task Run(ISelectedFiles files, string target, string notes, CancellationToken ct)
    {
        foreach (var end in new[] { "done", "error", "cancel" })
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            string? piece = null, note = null;
            try
            {
                await files.Export(target, end, async file =>
                {
                    await file.WriteAsync(new byte[] { 1 }, ct);
                    file.Flush(true);
                    piece = Directory.GetFiles(target).Single(path => StageNames.IsStage(Path.GetFileName(path)));
                    note = Directory.GetFiles(notes).Single();
                    Check.Require(Path.GetFileName(note) == Path.GetFileName(piece), "The note does not have the name of its piece");
                    Check.Require(StageNames.IsExport(Path.GetFileName(piece)), "The piece is not an export of the download");
                    try { File.ReadAllText(note); throw new InvalidDataException("The note of a running download can be read"); }
                    catch (IOException) { }
                    DownloadNote.Clear(notes, null);
                    Check.Require(File.Exists(note) && File.Exists(piece), "A start took the note or the piece of a running download");
                    if (end == "error") throw new IOException(end);
                    if (end == "cancel") stop.Cancel();
                }, stop.Token);
                Check.Require(end == "done", "A stopped download was published: " + end);
            }
            catch (IOException e) when (end == "error" && e.Message == end) { }
            catch (OperationCanceledException) when (end == "cancel" && !ct.IsCancellationRequested) { }
            Check.Require(note != null && !File.Exists(note) && !File.Exists(piece) && File.Exists(Path.Combine(target, end)) == (end == "done"),
                "The download left its note or its piece, or lost its file: " + end);
        }
    }
}
