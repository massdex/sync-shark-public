using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>Owns the diagnostics archives. Each is built from explicit engine paths, never from the account store or the data root.</summary>
internal static class DiagnosticArchive
{
    internal const string VersionEntry = "version.txt", HealthEntry = "health-check.txt";

    internal static void Delete(string archive) => File.Delete(archive);

    /// <summary>Builds an archive. Each holds a full copy of the database, so a finished one replaces the earlier ones.</summary>
    internal static async Task<string> Build(string root, string cache, string exportDirectory, string version, string report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var earlier = Directory.CreateDirectory(exportDirectory).GetFiles();
        var name = ResourceNames.NewId();
        var zip = Path.Combine(exportDirectory, name + ".zip");
        var backup = Path.Combine(cache, name + ".db");
        try
        {
            using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
            using (var writer = new StreamWriter(archive.CreateEntry(VersionEntry).Open())) writer.WriteLine(version);
            using (var writer = new StreamWriter(archive.CreateEntry(HealthEntry).Open())) writer.WriteLine(report);
            var logs = new DirectoryInfo(ResourceNames.LogDirectory(root));
            if (logs.Exists)
                foreach (var file in logs.EnumerateFiles(ResourceNames.LogPattern))
                {
                    using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    await Copy(input, ResourceNames.LogsFolder + "/" + file.Name);
                }
            var database = ResourceNames.DatabasePath(root);
            if (File.Exists(database))
            {
                token.ThrowIfCancellationRequested();
                StoreBackup.CopyTo(database, backup);
                using var input = File.OpenRead(backup);
                await Copy(input, ResourceNames.EngineFolder + "/" + ResourceNames.DatabaseFile);
            }
            token.ThrowIfCancellationRequested();

            async Task Copy(Stream input, string entryName)
            {
                using var entry = archive.CreateEntry(entryName).Open();
                await input.CopyToAsync(entry, token);
            }
        }
        catch { File.Delete(zip); throw; }
        finally { File.Delete(backup); }
        foreach (var file in earlier) file.Delete();
        return zip;
    }
}
