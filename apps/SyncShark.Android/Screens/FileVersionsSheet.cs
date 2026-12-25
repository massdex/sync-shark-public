using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using Call = System.Func<string,object,System.Threading.CancellationToken,System.Func<System.Text.Json.JsonElement,System.Threading.Tasks.Task>?,System.Threading.Tasks.Task<SyncShark.Cli.Shared.Api.ApiResult>>;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Screens;

/// <summary>Shows the versions that Dropbox keeps of one file in a sheet, in Dropbox's order, each with Download and Restore, or why they could not be read.</summary>
internal static class FileVersionsSheet
{
    /// <summary>Opens the sheet for <paramref name="target"/> and reads its versions through <paramref name="call"/>. Closing the sheet, or the end of the activity, stops the read.
    /// <paramref name="download"/> and <paramref name="restore"/> get the version that the user chose; the sheet is closed by then.</summary>
    internal static void Show(ScreenActivity ui, Call call, string account, Target target, Action<string> download, Action<string> restore)
    {
        var sheet = DetailSheet.Create(ui, ClientText.Get(ClientKey.FilesVersions), out var body, out _);
        ui.Label(target.Item.Name, body);
        var stop = new CancellationTokenSource();
        // Android does not close the sheet of an activity that ends, as it does when the phone is turned.
        var turned = ui.Token.Register(() => sheet.Dismiss());
        sheet.DismissEvent += (_, _) =>
        {
            turned.Dispose();
            stop.Cancel();
        };
        sheet.Show();
        ui.Run(Read, stop.Token);

        // The host does not log a read, so its start and its end are written here.
        async Task Read()
        {
            LogFiles.Start(nameof(ItemRevisions));
            var reading = InlineFolderLoad.Loading(ui);
            body.AddView(reading);
            try
            {
                var reply = await call(ScreenHost.Method(nameof(ItemRevisions)), new ItemRevisions(account, target.Path), stop.Token, null);
                stop.Token.ThrowIfCancellationRequested();
                if (!reply.IsOk()) throw InlineFolderLoad.Refused(reply);
                var versions = ScreenHost.Value<RevisionList>(reply.Value);
                foreach (var version in versions.Items) Add(version);
                if (versions.More) ui.Label(ClientText.Get(ClientKey.FilesMoreVersions), body);
                LogFiles.Result(nameof(ItemRevisions), ApiResult.Ok);
            }
            catch (Exception) when (stop.IsCancellationRequested) { LogFiles.Result(nameof(ItemRevisions), LogLine.Stopped); }
            catch (Exception e) when (e is not OutOfMemoryException) { ui.Label(LogFiles.Report(nameof(ItemRevisions), e), body); }
            finally { body.RemoveView(reading); }
        }

        void Add(RevisionEntry version)
        {
            ui.Label(ClientText.Format(ClientKey.FilesVersion, DateTimeOffset.FromUnixTimeSeconds(version.Modified).LocalDateTime, ClientText.FormatSize((ulong)version.Size), version.Rev), body);
            var line = new LinearLayout(ui);
            Offer(ClientKey.FilesDownload, download);
            Offer(ClientKey.FilesRestore, restore);
            body.AddView(line);

            void Offer(ClientKey label, Action<string> act)
            {
                var button = DetailSheet.Styled(ui, ClientText.Get(label), Resource.Attribute.materialButtonStyle);
                button.Click += (_, _) =>
                {
                    sheet.Dismiss();
                    act(version.Rev);
                };
                DetailSheet.Beside(line, button);
            }
        }
    }
}
