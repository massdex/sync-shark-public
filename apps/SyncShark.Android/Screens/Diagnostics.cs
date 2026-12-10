#if SYNC_SHARK_DIAGNOSTICS
using System.Reflection;
using System.Threading.Tasks;
using Android.Content;
using AndroidX.Core.Content;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Screens;

/// <summary>Shares only a version stamp, retained run logs and a consistent SQLite backup.</summary>
internal static class Diagnostics
{
    internal static async Task Share(Main ui)
    {
        var root=FolderAccess.DataRoot(ui); var cache=ui.CacheDir.AbsolutePath;
        var version=typeof(Main).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;
        var report=HealthChecks.Report(ui,HealthChecks.Read(ui,ui.AccountHealth));
        var zip=await Task.Run(()=>DiagnosticArchive.Build(root,cache,version,report));
        if(ui.IsDestroyed || ui.IsFinishing) return;
        var uri=FileProvider.GetUriForFile(ui,ui.PackageName+".diagnostics",new Java.IO.File(zip));
        using var send=new Intent(Intent.ActionSend); send.SetType("application/zip"); send.PutExtra(Intent.ExtraStream,uri);
        send.ClipData=ClipData.NewRawUri(string.Empty,uri); send.AddFlags(ActivityFlags.GrantReadUriPermission);
        ui.StartActivity(Intent.CreateChooser(send,ui.GetString(Resource.String.export_diagnostics)));
    }
}
#endif
