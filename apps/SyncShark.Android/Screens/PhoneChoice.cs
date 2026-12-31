using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Asks for a folder of the phone. An open question belongs to no page: it is asked again on the page that Android builds when the phone is turned, and it waits while a page is in front whose device button could change the source beneath it.</summary>
internal static class PhoneChoice
{
    private static Action? asking; // every question without an answer

    /// <summary>Asks the open questions again that are no longer on the screen, once the page is complete, because the folder page takes its place.</summary>
    internal static void AskAgain(Main ui) => ui.Window!.DecorView.Post(() => asking?.Invoke());

    /// <summary>The folder for the action with this title, or null when the user closes a question, a window or the page.
    /// Android's window refuses the top of the storage and the Download folder and does not tell the app, so the app's own page stands beside it, open at <paramref name="start"/>.</summary>
    internal static async Task<string?> Folder(string title, string start)
    {
        while (await Ask<bool?>(null, (ui, answer) => DetailSheet.Confirmation(ui).SetTitle(title)
            .SetItems([ClientText.Get(ClientKey.ChooseFolder), ui.GetString(Resource.String.picker_storage)], place => answer(place == 1))) is { } own)
        {
            if (!own) return await SystemWindow.Folder();
            if (await Page(title, start) is not "" and var folder) return folder;
        }
        return null;
    }

    /// <summary>The folder the user ticks on the app's own page: null when the page is cancelled, "" when it is saved without a tick that it shows.
    /// Without a title it is the page for a folder of a pair, which says what the ticks do.</summary>
    internal static async Task<string?> Page(string? title, string start)
    {
        const string action = nameof(ClientKey.ChooseFolderTitle);
        string? chosen = null;
        var here = start; // the folder on the page
        LogFiles.Result(action, LogFiles.Requested);
        var folder = await Answer<string?>((ui, answer) =>
        {
            PhoneFolderPicker page = null!;
            page = new(ui, save => answer(!save ? null : chosen != null && page.Lists(chosen) ? chosen : ""),
                (path, _, refresh) => new(null, chosen == path, false, () => { chosen = chosen == path ? null : path; refresh(); }),
                path =>
                {
                    if (path != chosen && path != Path.GetDirectoryName(chosen)) chosen = null; // Another folder starts without a tick.
                    here = path;
                    return Task.Run(() => FolderAccess.Children(path).Select(name => new FolderChild(name, true)).ToArray());
                },
                null, null, () => chosen != null) { Purpose = title };
            page.Show(chosen == null ? start : here);
            var folders = ui.Page;
            return () => ui.Page == folders;
        });
        SystemWindow.Log(action, string.IsNullOrEmpty(folder) ? 0 : 1);
        return folder;
    }

    /// <summary>Asks in a sheet with Cancel; <paramref name="closed"/> is the answer of a sheet that is closed.</summary>
    internal static Task<T> Ask<T>(T closed, Func<Main, Action<T>, ConfirmationSheet> build) => Answer<T>((ui, answer) =>
    {
        var sheet = build(ui, answer).SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Dialog;
        sheet.DismissEvent += (_, _) => answer(closed);
        sheet.Show();
        return () => sheet.IsShowing;
    });

    // The first answer of the user counts. A page that goes away answers nothing: the question is asked again on the next one, and also when
    // its own page was drawn anew over it. The show function returns whether the question is still on the screen.
    private static Task<T> Answer<T>(Func<Main, Action<T>, Func<bool>> show)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Main? asked = null;
        Func<bool> visible = () => false;
        Again();
        asking += Again;
        return answer.Task;

        void Again()
        {
            if (Main.Shown is not { IsFinishing: false } page || Main.ShowsDevice(page.peer) || page == asked && visible()) return;
            asked = page;
            visible = show(page, value => { if (page == Main.Shown && answer.TrySetResult(value)) asking -= Again; });
        }
    }
}
