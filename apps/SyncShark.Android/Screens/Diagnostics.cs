using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using AndroidX.Core.Content;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shares only a version stamp, retained run logs and a consistent SQLite backup.</summary>
internal static class Diagnostics
{
    internal static async Task Share(Main ui, CancellationToken token)
    {
        var root = FolderAccess.DataRoot(ui);
        var cache = ui.CacheDir!.AbsolutePath;
        var version = typeof(Main).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var report = HealthChecks.Report(ui, HealthChecks.Read(ui));
        var directory = DiagnosticsProvider.ExportDirectory(ui, cache);
        var zip = await Task.Run(() => DiagnosticArchive.Build(root, cache, directory, version, report, token), token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (ui.IsDestroyed || ui.IsFinishing)
            {
                DiagnosticArchive.Delete(zip);
                return;
            }
            var uri = FileProvider.GetUriForFile(ui, ui.PackageName + DiagnosticsProvider.AuthoritySuffix, new Java.IO.File(zip));
            using var send = new Intent(Intent.ActionSend);
            send.SetType("application/zip");
            send.PutExtra(Intent.ExtraStream, uri);
            send.ClipData = ClipData.NewRawUri(string.Empty, uri);
            send.AddFlags(ActivityFlags.GrantReadUriPermission);
            ui.StartActivity(Intent.CreateChooser(send, ClientText.Get(ClientKey.ExportDiagnostics)));
            LogFiles.Result(nameof(ClientKey.ExportDiagnostics), LogLine.Requested);
        }
        catch
        {
            DiagnosticArchive.Delete(zip);
            throw;
        }
    }
}
