using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Provider;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result.Contract;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Document = Android.Net.Uri;

namespace SyncShark.Android.Screens;

/// <summary>The Backup rows of Settings: save a copy of the pairs and settings, and restore one after a question. A failure stays below the rows.</summary>
internal sealed class SettingsCopy
{
    private const string JsonType = "application/json";
    private const string Overwrite = "wt"; // ContentResolver's mode that also drops the rest of a longer file.
    // The running work and the last outcome belong to no page: a page is built again when the phone is turned, when a file
    // chooser closes and after a restore. The page that is there only shows them.
    private static string? outcome;
    private static bool busy;
    private static SettingsCopy? shown;
    private static readonly ScreenHost host = new(CancellationToken.None);
    private readonly Main ui;
    private readonly SystemWindow save, open;
    private TextView? line;

    /// <summary>Made with its activity, so that a choice made while Android rebuilt that activity still arrives.</summary>
    internal SettingsCopy(Main ui)
    {
        this.ui = ui;
        shown = this;
        ui.Token.Register(() => { if (shown == this) shown = null; });
        save = new(ui, nameof(ClientKey.SaveBackup), new ActivityResultContracts.CreateDocument(JsonType),
            given => { if (given is [var target]) Work(nameof(BackupSave), copy => SaveTo(target, copy)); });
        open = new(ui, nameof(ClientKey.FilesRestore), new ActivityResultContracts.OpenDocument(),
            given => { if (given is [var source]) Work(nameof(BackupRestore), copy => RestoreFrom(source, copy)); });
    }

    /// <summary>Asks where the copy goes, and saves it there.</summary>
    internal void Save() => Choose(save, new Java.Lang.String(ResourceNames.SettingsFile));

    /// <summary>Asks for a copy, and restores it once its list is confirmed. The pairs' folders need Android's file access first.</summary>
    internal void Restore()
    {
        if (!FolderAccess.Allowed) { FolderAccess.OpenSettings(ui); return; }
        Choose(open, SystemWindow.AnyFile);
    }

    /// <summary>Shows the last outcome in this line of the page, and each later one.</summary>
    internal void Show(TextView outcomeLine)
    {
        line = outcomeLine;
        line.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        ShowOutcome();
        PhoneChoice.AskAgain(ui);
    }

    private static Context App => global::Android.App.Application.Context;

    private static void Tell(string? text)
    {
        outcome = text;
        shown?.ShowOutcome();
    }

    private void ShowOutcome()
    {
        if (line == null) return;
        line.Text = outcome;
        line.Visibility = outcome == null ? ViewStates.Gone : ViewStates.Visible;
    }

    private void Choose(SystemWindow window, Java.Lang.Object input)
    {
        if (!busy && !window.Open(input)) Tell(ui.GetString(Resource.String.request_not_completed));
    }

    // The host reads and writes files by path, the choosers answer with a document of any app: a private copy stands
    // between them.
    private void Work(string operation, Func<string, Task> work) => ui.Run(async () =>
    {
        if (busy) return;
        string? copy = null;
        busy = true;
        Tell(null);
        try
        {
            copy = SelectedFiles.NewCopy(ResourceNames.SettingsFile);
            await work(copy);
        }
        catch (WarningException error) { Tell(error.Message); }
        catch (Exception error) when (Refused(error))
        {
            LogFiles.Result(operation, ApiResult.Failed, detail: RunLog.FailureTag(error));
            Tell(App.GetString(Resource.String.storage_operation_failed));
        }
        finally
        {
            busy = false;
            SelectedFiles.DropCopy(copy);
        }
    });

    private static async Task SaveTo(Document target, string copy)
    {
        var reply = await host.Request(ScreenHost.Method(nameof(BackupSave)), new BackupSave(copy));
        if (!reply.IsOk()) throw new WarningException(ScreenHost.Failure(reply));
        var name = await Task.Run(async () =>
        {
            await using var from = File.OpenRead(copy);
            try
            {
                await using var to = App.ContentResolver!.OpenOutputStream(target, Overwrite) ?? throw new IOException();
                await from.CopyToAsync(to);
            }
            catch (Exception error) when (Refused(error))
            {
                LogFiles.Result(nameof(BackupSave), ApiResult.Failed, detail: RunLog.FailureTag(error));
                throw new WarningException(App.GetString(Resource.String.backup_incomplete), error);
            }
            return Name(target);
        });
        LogFiles.Result(nameof(ClientKey.SaveBackup), ApiResult.Ok); // The host has logged only its private copy.
        Tell(ClientText.Format(ClientKey.BackupSaved, name));
    }

    // Nothing changes before the list is confirmed, and then exactly the list is restored.
    private static async Task RestoreFrom(Document source, string copy)
    {
        var name = await Task.Run(async () =>
        {
            await SelectedFiles.FillCopy(source, copy);
            return Name(source);
        });
        Task<ApiResult> Send(BackupRestore request) => host.Request(ScreenHost.Method(nameof(BackupRestore)), request);
        // The user knows the chosen file, not the private copy.
        T Value<T>(ApiResult reply) where T : class => ApiExchange.Optional<T>(reply) ?? throw new WarningException(ScreenHost.Failure(reply).Replace(copy, name));

        var listed = Value<RestoreList>(await Send(new(copy, Preview: true)));
        if (!await Ask(ClientText.Get(ClientKey.FilesRestore), string.Join("\n", listed.Items.Select(row => row.Text)))) return;
        var rows = Value<Page<RestoreRow>>(await NetworkPolicy.Restore(App, () => Send(new(Listed: listed)))).Items.ToArray();
        await UseAppearance();
        // Names repeat, so only the pair's line from the list tells which pair a folder is for.
        var lines = listed.Items.Where(row => row.Pair != null).ToDictionary(row => row.Pair!, row => row.Text);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Status != ApiResult.Missing) continue;
            if (await ChooseFolder(lines[row.Pair!]) is { } folder)
            {
                var reply = await Send(new(Listed: listed, Pair: row.Pair, Local: folder));
                rows[i] = ApiExchange.Optional<Page<RestoreRow>>(reply)?.Items.Single() ?? row with { Text = ClientText.Format(ClientKey.HomeLine, row.Name, ScreenHost.Failure(reply)) };
            }
            else
            {
                LogFiles.Result(nameof(BackupRestore), LogLine.Stopped, detail: row.Pair!);
                rows[i] = row with { Text = ClientText.Format(ClientKey.HomeLine, row.Name, ClientText.Get(ClientKey.NoticeShortFailSkipped)) };
            }
        }
        Tell(string.Join("\n", rows.Select(row => row.Text)));
        // Every page reads the restored settings again.
        if (shown is { ui.IsFinishing: false } page) page.ui.Recreate();
    }

    private static async Task UseAppearance()
    {
        if (await Appearance.Saved() is not { } saved) return;
        var appearance = new Appearance(App);
        if (saved.Theme is { } theme) appearance.Select(theme);
        if (saved.StatusIcons is { } icons) appearance.Select(icons);
    }

    /// <summary>The folder the user ticks on the app's own folder page, or null when the question or the page is cancelled. Saved with no folder ticked, the question comes again.</summary>
    private static async Task<string?> ChooseFolder(string pair)
    {
        while (await Ask(ClientText.Format(ClientKey.ChooseFolderTitle, DeviceWords.Device), pair))
            if (await PhoneChoice.Page(null, FolderAccess.SharedRoot) is not "" and var folder) return folder;
        return null;
    }

    private static Task<bool> Ask(string title, string message) => PhoneChoice.Ask(false, (ui, answer) =>
        DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message).SetPositiveButton(title, (_, _) => answer(true)));

    // Another app serves the document, so any Java failure can come back.
    private static bool Refused(Exception error) => InlineFolderLoad.Expected(error) || error is Java.Lang.RuntimeException;

    // The name the document's app shows for it. An app that does not tell it changes nothing about the file, so its address names it then.
    private static string Name(Document document)
    {
        string? name = null;
        try
        {
            using var row = App.ContentResolver!.Query(document, [IOpenableColumns.DisplayName], null, null, null);
            if (row?.MoveToFirst() == true) name = row.GetString(0);
        }
        catch (Exception error) when (Refused(error)) { LogFiles.Result(nameof(IOpenableColumns.DisplayName), ApiResult.Refused, detail: RunLog.FailureTag(error)); }
        return name ?? document.LastPathSegment ?? "";
    }
}
