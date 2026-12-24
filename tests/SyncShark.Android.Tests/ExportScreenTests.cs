#nullable enable
using Android.App;
using Android.Systems;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Leaves Settings while the real exporter is reading a log that has not reached EOF.</summary>
internal static class ExportScreenTests
{
    private static async Task Replaces(Instrumentation runner, Main main, DirectoryInfo exports)
    {
        var earlier = Path.Combine(exports.FullName, "earlier.zip");
        File.WriteAllText(earlier, "");
        using var filter = new IntentFilter(Intent.ActionChooser);
        var chooser = runner.AddMonitor(filter, null, true)!;
        try
        {
            var handed = UpdateCheckTests.Results(nameof(ClientKey.ExportDiagnostics));
            Task shared = Task.CompletedTask;
            runner.RunOnMainSync(() => shared = Diagnostics.Share(main, default));
            await shared;
            Check.Require(chooser.Hits == 1 && !File.Exists(earlier) && exports.GetFiles().Length == 1, "A finished export replaces the earlier ones");
            Check.Require(handed().SequenceEqual([LogLine.Requested + "|"]), "The export handed to the chooser is logged once");
        }
        finally { runner.RemoveMonitor(chooser); }
    }

    internal static async Task Cancel(Instrumentation runner, Main main)
    {
        var cache = main.CacheDir!.AbsolutePath;
        var exports = Directory.CreateDirectory(DiagnosticsProvider.ExportDirectory(main, cache));
        await Replaces(runner, main, exports);
        var saved = exports.GetFiles().Select(f => f.Name).ToHashSet();
        var logs = Directory.CreateDirectory(ResourceNames.LogDirectory(FolderAccess.DataRoot(main)));
        var fifo = Path.Combine(logs.FullName, Guid.NewGuid().ToString("N") + ResourceNames.LogExtension);
        Os.Mkfifo(fifo, OsConstants.SIrusr | OsConstants.SIwusr);
        Java.IO.FileDescriptor? writer = null;
        var chooser = runner.AddMonitor(new IntentFilter(Intent.ActionChooser), null, true)!;
        try
        {
            runner.RunOnMainSync(() =>
            {
                main.Navigation.SelectedItemId = Resource.Id.tab_settings;
                var row = UiWait.Tree(main.Page).First(v => v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text == ClientText.Get(ClientKey.ExportDiagnostics));
                Check.Require(row.PerformClick(), nameof(ClientKey.ExportDiagnostics));
            });
            // Nonblocking open succeeds only once the exporter opens this FIFO for reading.
            await StageLimit.Run("exporter opens the unfinished log", async token =>
            {
                while (writer == null)
                {
                    token.ThrowIfCancellationRequested();
                    try { writer = Os.Open(fifo, OsConstants.OWronly | OsConstants.ONonblock, 0); }
                    catch (ErrnoException e) when (e.Errno == OsConstants.Enxio) { await Task.Yield(); }
                }
            });
            var zip = exports.GetFiles().Single(f => !saved.Contains(f.Name));
            using var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(main, main.PackageName + DiagnosticsProvider.AuthoritySuffix, new Java.IO.File(zip.FullName));
            Check.Require(uri!.Scheme == ContentResolver.SchemeContent, nameof(DiagnosticsProvider));
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
            // Wake an already pending read, but withhold EOF. An entry-only guard cannot finish.
            try { Os.Write(writer, [1], 0, 1); } catch (ErrnoException e) when (e.Errno == OsConstants.Epipe) { }
            await UiWait.Rendered(runner, main, () => !File.Exists(zip.FullName), nameof(Cancel));
            Check.Require(chooser.Hits == 0 && !File.Exists(Path.Combine(cache, Path.ChangeExtension(zip.Name, ".db"))) &&
                saved.SetEquals(exports.GetFiles().Select(f => f.Name)), nameof(Cancel));
        }
        finally
        {
            // Release even an exporter still opening the fixture on a failed assertion.
            writer ??= Os.Open(fifo, OsConstants.ORdwr | OsConstants.ONonblock, 0);
            File.Delete(fifo);
            Os.Close(writer);
            runner.RemoveMonitor(chooser);
        }
    }
}
