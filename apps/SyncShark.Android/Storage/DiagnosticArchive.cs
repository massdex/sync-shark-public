#if SYNC_SHARK_DIAGNOSTICS
using System.IO;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Builds an archive from explicit engine paths, never from the account store or the data root.</summary>
internal static class DiagnosticArchive
{
    internal static string Build(string root,string cache,string version)
    {
        var output=Directory.CreateDirectory(Path.Combine(cache,"diagnostics"));
        var name=ResourceNames.NewId(); var zip=Path.Combine(output.FullName,name+".zip");
        var backup=Path.Combine(cache,name+".db");
        try {
            using var archive=ZipFile.Open(zip,ZipArchiveMode.Create);
            using(var writer=new StreamWriter(archive.CreateEntry("version.txt").Open())) writer.WriteLine(version);
            var logs=new DirectoryInfo(ResourceNames.LogDirectory(root));
            if(logs.Exists) foreach(var file in logs.EnumerateFiles(ResourceNames.LogPattern)) {
                using var input=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var entry=archive.CreateEntry(ResourceNames.LogsFolder+"/"+file.Name).Open(); input.CopyTo(entry);
            }
            var database=ResourceNames.DatabasePath(root);
            if(File.Exists(database)) {
                using(var source=Connection(database,SqliteOpenMode.ReadOnly))
                using(var copy=Connection(backup,SqliteOpenMode.ReadWriteCreate)) source.BackupDatabase(copy);
                archive.CreateEntryFromFile(backup,ResourceNames.EngineFolder+"/"+ResourceNames.DatabaseFile);
            }
            return zip;
        } catch(SqliteException e) { File.Delete(zip); throw new IOException(null,e); }
        catch { File.Delete(zip); throw; }
        finally { File.Delete(backup); }
    }
    private static SqliteConnection Connection(string path,SqliteOpenMode mode)
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=mode,Pooling=false}.ToString());
        connection.Open(); return connection;
    }
}
#endif
