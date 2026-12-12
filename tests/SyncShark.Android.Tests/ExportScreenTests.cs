#if SYNC_SHARK_DIAGNOSTICS
using Android.App;
using Android.Systems;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

/// <summary>Leaves Settings while the real exporter is reading a log that has not reached EOF.</summary>
internal static class ExportScreenTests
{
    internal static async Task Cancel(Instrumentation runner,Main main)
    {
        var cache=main.CacheDir!.AbsolutePath;
        var exports=Directory.CreateDirectory(DiagnosticsProvider.ExportDirectory(main,cache));
        var saved=exports.GetFiles().Select(f=>f.Name).ToHashSet();
        var logs=Directory.CreateDirectory(ResourceNames.LogDirectory(FolderAccess.DataRoot(main)));
        var fifo=Path.Combine(logs.FullName,Guid.NewGuid().ToString("N")+ResourceNames.LogExtension);
        Os.Mkfifo(fifo,OsConstants.SIrusr|OsConstants.SIwusr);
        Java.IO.FileDescriptor? writer=null;
        var chooser=runner.AddMonitor(new IntentFilter(Intent.ActionChooser),null,true)!;
        try {
            runner.RunOnMainSync(()=>{
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                var row=ShellNavigationTests.Tree(main.Page).First(v=>v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text==main.GetString(Resource.String.export_diagnostics));
                Check.Require(row.PerformClick(),nameof(Resource.String.export_diagnostics));
            });
            // Nonblocking open succeeds only once the exporter opens this FIFO for reading.
            await StageLimit.Run("exporter opens the unfinished log",async token=>{
                while(writer==null) {
                    token.ThrowIfCancellationRequested();
                    try { writer=Os.Open(fifo,OsConstants.OWronly|OsConstants.ONonblock,0); }
                    catch(ErrnoException e) when(e.Errno==OsConstants.Enxio) { await Task.Yield(); }
                }
            });
            var zip=exports.GetFiles().Single(f=>!saved.Contains(f.Name));
            using var uri=AndroidX.Core.Content.FileProvider.GetUriForFile(main,main.PackageName+DiagnosticsProvider.AuthoritySuffix,new Java.IO.File(zip.FullName));
            Check.Require(uri.Scheme==ContentResolver.SchemeContent,nameof(DiagnosticsProvider));
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
            // Wake an already pending read, but withhold EOF. An entry-only guard cannot finish.
            try { Os.Write(writer,[1],0,1); } catch(ErrnoException e) when(e.Errno==OsConstants.Epipe) { }
            await ShellNavigationTests.Rendered(runner,main,()=>!File.Exists(zip.FullName),nameof(Cancel));
            Check.Require(chooser.Hits==0 && !File.Exists(Path.Combine(cache,Path.ChangeExtension(zip.Name,".db"))) &&
                saved.SetEquals(exports.GetFiles().Select(f=>f.Name)),nameof(Cancel));
        } finally {
            // Release even an exporter still opening the fixture on a failed assertion.
            writer??=Os.Open(fifo,OsConstants.ORdwr|OsConstants.ONonblock,0);
            File.Delete(fifo); Os.Close(writer); runner.RemoveMonitor(chooser);
        }
    }
}
#endif
