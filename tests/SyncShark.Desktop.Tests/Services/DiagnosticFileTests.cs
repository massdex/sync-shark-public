using System.IO;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The log of failure details stays within its size without losing the newest ones for good.</summary>
public sealed class DiagnosticFileTests
{
    /// <summary>A full file keeps its size; the next start writes to its own, which the export holds and the host deletes when it is old.</summary>
    [Fact]
    public async Task A_new_start_writes_after_the_file_of_the_last_one_was_full()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var settings = SettingsParser.Load() with { DiagnosticLogMaxBytes = 20 };
            var full = LogFiles.NewAppLog(root.FullName);
            await DiagnosticFile.Append(full, "first detail", settings, default);
            await DiagnosticFile.Append(full, "too much", settings, default);
            var next = LogFiles.NewAppLog(root.FullName);
            await DiagnosticFile.Append(next, "newest detail", settings, default);

            var export = Path.Combine(root.FullName, LogRetention.ExportName);
            var logs = ResourceNames.LogDirectory(root.FullName);
            await LogRetention.ExportAsync(logs, export, settings.LogReadBufferBytes, default);
            var text = await File.ReadAllTextAsync(export);
            Assert.Contains("first detail", text, StringComparison.Ordinal);
            Assert.Contains("newest detail", text, StringComparison.Ordinal);
            Assert.DoesNotContain("too much", text, StringComparison.Ordinal);

            File.SetLastWriteTimeUtc(full, DateTime.UnixEpoch);
            LogRetention.Prune(logs, TimeSpan.FromDays(settings.LogRetentionDays), DateTimeOffset.UtcNow, error => throw error);
            Assert.Equal(next, Assert.Single(Directory.GetFiles(logs)));
        }
        finally { root.Delete(true); }
    }
}
