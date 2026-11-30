using SyncShark.Core.Store;
using SyncShark.Import;

namespace SyncShark.Host;

public static class ImportStep
{
    public static async Task<string?> RunAsync(string engineFolder, CancellationToken ct)
    {
        var final = Path.Combine(engineFolder, ResourceNames.DatabaseFile);
        var source = Path.Combine(engineFolder, Importer.SourceFile);
        var stage = final + ".import";
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Present(final) || !Present(source)) return null;
            // An unpublished stage is disposable, even if some pair transactions committed before a crash.
            File.Delete(stage + "-wal");
            File.Delete(stage + "-shm");
            File.Delete(stage);
            await using (var db = await Db.OpenAsync(stage, ct))
                await Importer.RunAsync(source, db.Base, ct);
            // Non-pooled connections checkpoint on last close. Never publish a main file without its committed WAL.
            var wal = new FileInfo(stage + "-wal");
            if (wal.Exists && wal.Length != 0) throw new IOException(Text.Get(TextKey.ImportUncheckpointedWal));
            ct.ThrowIfCancellationRequested();
            File.Move(stage, final);
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            return e.Message;
        }
    }

    private static bool Present(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
