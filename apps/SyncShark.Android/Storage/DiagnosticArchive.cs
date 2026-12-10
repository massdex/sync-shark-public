#if SYNC_SHARK_DIAGNOSTICS
using System.IO;
using System.IO.Compression;
using SyncShark.Core.Store;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Builds an archive from explicit engine paths, never from the account store or the data root.</summary>
internal static class DiagnosticArchive
{
    internal static string Build(string root,string cache,string version,string report)
    {
        var output=Directory.CreateDirectory(Path.Combine(cache,"diagnostics"));
        var name=ResourceNames.NewId(); var zip=Path.Combine(output.FullName,name+".zip");
        var backup=Path.Combine(cache,name+".db");
        try {
            using var archive=ZipFile.Open(zip,ZipArchiveMode.Create);
            using(var writer=new StreamWriter(archive.CreateEntry("version.txt").Open())) writer.WriteLine(version);
            using(var writer=new StreamWriter(archive.CreateEntry("health-check.txt").Open())) writer.WriteLine(report);
            var logs=new DirectoryInfo(ResourceNames.LogDirectory(root));
            if(logs.Exists) foreach(var file in logs.EnumerateFiles(ResourceNames.LogPattern)) {
                using var input=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var entry=archive.CreateEntry(ResourceNames.LogsFolder+"/"+file.Name).Open(); input.CopyTo(entry);
            }
            var database=ResourceNames.DatabasePath(root);
            if(File.Exists(database)) {
                StoreBackup.CopyTo(database,backup);
                archive.CreateEntryFromFile(backup,ResourceNames.EngineFolder+"/"+ResourceNames.DatabaseFile);
            }
            return zip;
        } catch { File.Delete(zip); throw; }
        finally { File.Delete(backup); }
    }
}
#endif
