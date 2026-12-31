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
        string? zip = null;
        try
        {
            var root = FolderAccess.DataRoot(ui);
            var cache = ui.CacheDir!.AbsolutePath;
            var version = typeof(Main).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            var report = HealthChecks.Report(ui, HealthChecks.Read(ui));
            var directory = DiagnosticsProvider.ExportDirectory(ui, cache);
            zip = await Task.Run(() => DiagnosticArchive.Build(root, cache, directory, version, report, token), token);
            token.ThrowIfCancellationRequested();
            if (ui.IsDestroyed || ui.IsFinishing)
            {
                DiagnosticArchive.Delete(zip);
                LogFiles.Result(nameof(ClientKey.ExportDiagnostics), LogLine.Stopped);
                return;
            }
            var uri = FileProvider.GetUriForFile(ui, ui.PackageName + DiagnosticsProvider.AuthoritySuffix, new Java.IO.File(zip));
            using var send = new Intent(Intent.ActionSend);
            send.SetType("application/zip");
            send.PutExtra(Intent.ExtraStream, uri);
            send.ClipData = ClipData.NewRawUri(string.Empty, uri);
            send.AddFlags(ActivityFlags.GrantReadUriPermission);
            ui.StartActivity(Intent.CreateChooser(send, ClientText.Get(ClientKey.ExportDiagnostics)));
            LogFiles.Result(nameof(ClientKey.ExportDiagnostics), ApiResult.Ok);
        }
        catch (System.Exception error)
        {
            LogFiles.Result(nameof(ClientKey.ExportDiagnostics), error is System.OperationCanceledException ? ApiResult.Cancelled : ApiResult.Failed);
            if (zip != null) DiagnosticArchive.Delete(zip);
            throw;
        }
    }
}
