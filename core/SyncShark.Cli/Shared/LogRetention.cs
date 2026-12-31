using System.Text;
using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared;

/// <summary>Owns keeping retained logs: removing expired ones and copying them into a support export.</summary>
// One type: removal and support export both work over the retained-log inventory owned by LogFiles.
public static class LogRetention
{
    internal static string ExportName => "SyncShark-" + ResourceNames.NewId() + ".txt";
    internal static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads, KnownFolders.h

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
        await using var output = LogFiles.Output(destination, FileMode.CreateNew, FileShare.None);
        var buffer = new byte[bufferBytes];
        IEnumerator<string> paths;
        try { paths = Directory.EnumerateFiles(folder, ResourceNames.LogPattern).GetEnumerator(); }
        catch (DirectoryNotFoundException) { return; } // No operation has created the lazy log directory yet.
        using var entries = paths;
        while (entries.MoveNext()) {
            var path = entries.Current;
            if (LogFiles.LogId(path, out _) == null) continue;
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

    /// <summary>Deletes the engine's run logs (files with the log extension directly in the folder, not recursive)
    /// whose last write is older than the retention period. Reports each failure and continues with other logs. A missing folder prunes nothing.</summary>
    public static void Prune(string folder, TimeSpan olderThan, DateTimeOffset now, Action<Exception> report, ILog? logSink = null)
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
                        if (!LogFiles.Owned(source)) continue;
                        try { File.GetAttributes(source); }
                        catch (FileNotFoundException) { log.Delete(); }
                    } else if (log.Name.EndsWith(ResourceNames.LogExtension,OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && now.UtcDateTime - log.LastWriteTimeUtc > olderThan) {
                        log.Delete();
                        if (LogFiles.Owned(log.Name)) File.Delete(log.FullName+ResourceNames.ActivitySuffix);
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
