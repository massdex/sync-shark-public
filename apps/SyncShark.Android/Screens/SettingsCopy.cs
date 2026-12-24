#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Provider;
using Android.Runtime;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Document = Android.Net.Uri;

namespace SyncShark.Android.Screens;

/// <summary>The Backup rows of Settings: save a copy of the pairs and settings, and restore one after a question. A failure stays below the rows.</summary>
internal sealed class SettingsCopy
{
    private const string JsonType = "application/json", AnyType = "*/*";
    private const string Overwrite = "wt"; // ContentResolver's mode that also drops the rest of a longer file.
    // The page is built again when a file chooser closes and after a restore; the last outcome and the running work outlive it.
    private static string? outcome;
    private static bool busy;
    private readonly Main ui;
    private readonly ActivityResultLauncher save, open;
    // Not bound to a screen: a restore that has begun ends, also when the screen is turned.
    private readonly ScreenHost host = new(CancellationToken.None);
    private TextView? line;

    /// <summary>Made with its activity, so that a choice made while Android rebuilt that activity still arrives.</summary>
    internal SettingsCopy(Main ui)
    {
        this.ui = ui;
        save = ui.ActivityResultRegistry.Register(nameof(BackupSave), new ActivityResultContracts.CreateDocument(JsonType),
            new Chosen(nameof(ClientKey.SaveBackup), target => Work(nameof(BackupSave), copy => SaveTo(target, copy))));
        open = ui.ActivityResultRegistry.Register(nameof(BackupRestore), new ActivityResultContracts.OpenDocument(),
            new Chosen(nameof(ClientKey.FilesRestore), source => Work(nameof(BackupRestore), copy => RestoreFrom(source, copy))));
    }

    /// <summary>Asks where the copy goes, and saves it there.</summary>
    internal void Save() => Choose(nameof(ClientKey.SaveBackup), save, new Java.Lang.String(ResourceNames.SettingsFile));

    /// <summary>Asks for a copy, and restores it once its list is confirmed. The pairs' folders need Android's file access first.</summary>
    internal void Restore()
    {
        if (!FolderAccess.Allowed) { FolderAccess.OpenSettings(ui); return; }
        Choose(nameof(ClientKey.FilesRestore), open, Java.Lang.Object.FromArray(new[] { AnyType })!);
    }

    /// <summary>Shows the last outcome in this line of the page, and each later one.</summary>
    internal void Show(TextView outcomeLine)
    {
        line = outcomeLine;
        line.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        Tell(outcome);
    }

    private bool Alive => !ui.IsDestroyed && !ui.IsFinishing;

    private void Tell(string? text)
    {
        outcome = text;
        if (line == null) return;
        line.Text = text;
        line.Visibility = text == null ? ViewStates.Gone : ViewStates.Visible;
    }

    private void Choose(string action, ActivityResultLauncher chooser, Java.Lang.Object input)
    {
        if (busy) return;
        try { chooser.Launch(input); }
        catch (ActivityNotFoundException)
        {
            LogFiles.Result(action, ApiResult.Refused);
            Tell(ui.GetString(Resource.String.request_not_completed));
        }
    }

    // The host reads and writes files by path, the choosers answer with a document of any app: a private copy stands between them, and is
    // also the very file that the user confirms.
    private void Work(string operation, Func<string, Task> work) => ui.Run(async () =>
    {
        if (busy) return;
        busy = true;
        Tell(null);
        var folder = Directory.CreateDirectory(Path.Combine(ui.CacheDir!.AbsolutePath, ResourceNames.NewId()));
        try { await work(Path.Combine(folder.FullName, ResourceNames.SettingsFile)); }
        catch (WarningException error) { Tell(error.Message); }
        // Another app serves the document, so any Java failure can come back.
        catch (Exception error) when (InlineFolderLoad.Expected(error) || error is Java.Lang.RuntimeException)
        {
            LogFiles.Result(operation, ApiResult.Failed, detail: RunLog.FailureTag(error));
            Tell(ui.GetString(Resource.String.storage_operation_failed));
        }
        finally
        {
            busy = false;
            folder.Delete(true);
        }
    });

    private async Task SaveTo(Document target, string copy)
    {
        var reply = await host.Request(ScreenHost.Method(nameof(BackupSave)), new BackupSave(copy));
        if (!reply.IsOk()) throw new WarningException(ScreenHost.Failure(reply));
        var name = await Task.Run(async () =>
        {
            await using (var from = File.OpenRead(copy))
            await using (var to = ui.ContentResolver!.OpenOutputStream(target, Overwrite) ?? throw new IOException())
                await from.CopyToAsync(to);
            return Name(target);
        });
        LogFiles.Result(nameof(ClientKey.SaveBackup), ApiResult.Ok); // The host has logged only its private copy.
        Tell(ClientText.Format(ClientKey.BackupSaved, name));
    }

    // Nothing changes before the listed file is confirmed; its hash keeps every later call on that same file.
    private async Task RestoreFrom(Document source, string copy)
    {
        var name = await Task.Run(async () =>
        {
            await using (var from = ui.ContentResolver!.OpenInputStream(source) ?? throw new IOException())
            await using (var to = File.Create(copy))
                await from.CopyToAsync(to, ui.Token);
            return Name(source);
        }, ui.Token);
        Task<ApiResult> Send(BackupRestore request) => host.Request(ScreenHost.Method(nameof(BackupRestore)), request);
        // The user knows the chosen file, not the private copy.
        Page<RestoreRow> Rows(ApiResult reply) => ApiExchange.Optional<Page<RestoreRow>>(reply) ?? throw new WarningException(ScreenHost.Failure(reply).Replace(copy, name));

        var listed = Rows(await Send(new(copy, Preview: true)));
        if (!await Ask(ClientText.Get(ClientKey.FilesRestore), string.Join("\n", listed.Items.Select(row => row.Text)))) return;
        var confirmed = new BackupRestore(copy, Hash: listed.Next);
        var rows = Rows(await NetworkPolicy.Restore(ui, () => Send(confirmed))).Items.ToArray();
        void Show() => Tell(string.Join("\n", rows.Select(row => row.Text)));
        Show();
        await UseAppearance();
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Status != ApiResult.Missing) continue;
            // Names repeat, so only the pair's line from the list tells which pair the folder is for.
            if (await ChooseFolder(listed.Items.Single(item => item.Pair == row.Pair).Text) is { } folder)
            {
                var reply = await Send(confirmed with { Pair = row.Pair, Local = folder });
                rows[i] = ApiExchange.Optional<Page<RestoreRow>>(reply)?.Items.Single() ?? row with { Text = ClientText.Format(ClientKey.HomeLine, row.Name, ScreenHost.Failure(reply)) };
            }
            else
            {
                LogFiles.Result(nameof(BackupRestore), LogLine.Stopped, detail: row.Pair!);
                rows[i] = row with { Text = ClientText.Format(ClientKey.HomeLine, row.Name, ClientText.Get(ClientKey.NoticeShortFailSkipped)) };
            }
            Show();
        }
        // Every page reads the restored settings again.
        if (Alive) ui.Recreate();
    }

    private async Task UseAppearance()
    {
        if (await Appearance.Saved() is not { } saved) return;
        if (saved.Theme is { } theme) ui.Appearance.Select(theme);
        if (saved.StatusIcons is { } icons) ui.Appearance.Select(icons);
    }

    /// <summary>The folder the user ticks on the pair editor's folder page, or null when the question or the page is cancelled.</summary>
    private async Task<string?> ChooseFolder(string pair)
    {
        while (await Ask(ClientText.Format(ClientKey.ChooseFolderTitle, DeviceWords.Device), pair))
        {
            string? chosen = null;
            var kept = await Answer<bool>(answer => new PhoneFolderPicker(ui, keep => answer(keep),
                (path, _, refresh) => new(null, chosen == path, false, () => { chosen = chosen == path ? null : path; refresh(); }), null,
                (parent, name) => ui.Host.Request(ScreenHost.Method(nameof(CreateFolder)), new CreateLocalFolder(parent, name)), null,
                () => chosen != null).Show(FolderAccess.SharedRoot));
            if (!kept) return null;
            if (chosen != null) return chosen;
            // Saved with no folder ticked: the question comes again.
        }
        return null;
    }

    private Task<bool> Ask(string title, string message) => !Alive ? Task.FromResult(false) : Answer<bool>(answer =>
    {
        var sheet = DetailSheet.Confirmation(ui).SetTitle(title).SetMessage(message)
            .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).SetPositiveButton(title, (_, _) => answer(true)).Dialog;
        sheet.DismissEvent += (_, _) => answer(false);
        sheet.Show();
    });

    // The first answer counts; the question ends with its screen.
    private async Task<T> Answer<T>(Action<Action<T>> show)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ended = ui.Token.Register(() => answer.TrySetCanceled(ui.Token));
        show(value => answer.TrySetResult(value));
        return await answer.Task;
    }

    // The name the document's app shows for it.
    private string Name(Document document)
    {
        using var row = ui.ContentResolver!.Query(document, [IOpenableColumns.DisplayName], null, null, null);
        return (row?.MoveToFirst() == true ? row.GetString(0) : null) ?? document.LastPathSegment ?? "";
    }

    // The document the user chose in the system's file chooser; a cancelled chooser is only logged.
    private sealed class Chosen(string action, Action<Document> act) : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            if (result?.JavaCast<Document>() is { } document) act(document);
            else LogFiles.Result(action, LogLine.Stopped);
        }
    }
}
