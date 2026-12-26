using System.Text;

namespace SyncShark.Core.Act;

/// <summary>Remembers where the unfinished piece of a download by hand lies, for as long as the download runs. The note is a file with the name of the
/// piece that holds the full path of the piece; it stays open, and that is its lock. No failure of a note reaches the download or the start.</summary>
public sealed class DownloadNote : IDisposable
{
    private readonly FileStream file;
    private readonly ILog? log;

    private DownloadNote(FileStream file, ILog? log) => (this.file, this.log) = (file, log);

    /// <summary>Writes the note of a piece that is created next. Null when there is no folder for notes or the note cannot be written whole; then nothing
    /// is left of it, and the download goes on without one.</summary>
    public static DownloadNote? Write(string? folder, string piece, ILog? log)
    {
        if (folder == null) return null;
        var name = Path.GetFileName(piece);
        DownloadNote? note = null;
        try
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(folder);
            note = new(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0), log);
            note.file.Write(Encoding.UTF8.GetBytes(piece));
            return note;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Result(nameof(DownloadNote), e.GetType().Name, name, nameof(Write));
            note?.Dispose();
            return null;
        }
    }

    /// <summary>Closes the note and deletes it. Closing comes first, because Windows does not delete a file that is held; the system is not asked to
    /// delete it on closing, because it would then also do so when the app is killed.</summary>
    public void Dispose()
    {
        try
        {
            try { file.Dispose(); }
            finally { File.Delete(file.Name); }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Result(nameof(DownloadNote), e.GetType().Name, Path.GetFileName(file.Name), nameof(Dispose));
        }
    }

    /// <summary>At the start of the app: deletes each piece that a note names, then the note. The note of a running download cannot be read and stays, as
    /// does one whose piece cannot be deleted. A file with any other name is not a note and stays. A failure is logged and does not stop the start, whatever
    /// lies here.</summary>
    public static void Clear(string folder, ILog? log)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(path);
                if (!StageNames.IsExport(name)) continue;
                try
                {
                    var piece = File.ReadAllText(path);
                    if (Path.GetFileName(piece) == name) File.Delete(piece);
                    File.Delete(path);
                    log.Result(nameof(DownloadNote), nameof(Outcome.Done), name, nameof(Clear));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    log.Result(nameof(DownloadNote), e.GetType().Name, name, nameof(Clear));
                }
            }
        }
        catch (DirectoryNotFoundException) { } // There has been no download by hand yet.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Result(nameof(DownloadNote), e.GetType().Name, detail: nameof(Clear));
        }
    }
}
