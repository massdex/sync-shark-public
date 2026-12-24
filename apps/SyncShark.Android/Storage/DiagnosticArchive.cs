using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using SyncShark.Core.Store;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Builds an archive from explicit engine paths, never from the account store or the data root.</summary>
internal static class DiagnosticArchive
{
    internal const string VersionEntry = "version.txt", HealthEntry = "health-check.txt";

    internal static async Task<string> Build(string root, string cache, string exportDirectory, string version, string report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var output = Directory.CreateDirectory(exportDirectory);
        var name = ResourceNames.NewId();
        var zip = Path.Combine(output.FullName, name + ".zip");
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
            return zip;

            async Task Copy(Stream input, string entryName)
            {
                using var entry = archive.CreateEntry(entryName).Open();
                await input.CopyToAsync(entry, token);
            }
        }
        catch { File.Delete(zip); throw; }
        finally { File.Delete(backup); }
    }
}
