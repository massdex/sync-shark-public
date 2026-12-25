using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Android.Runtime;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host;
using Document = Android.Net.Uri;

namespace SyncShark.Android.Screens;

/// <summary>One of Android's own windows for files or a folder. It is made with its activity, so that a choice made while Android built that activity again still arrives.</summary>
internal sealed class SystemWindow : Java.Lang.Object, IActivityResultCallback
{
    private const string AnyType = "*/*";
    // Who waits for the files or the folder belongs to no page: the phone can be turned while the window is open.
    private static TaskCompletionSource<Document[]>? asked;
    private readonly Main ui;
    private readonly string action;
    private readonly Action<Document[]> given;
    private readonly ActivityResultLauncher launcher;

    /// <summary><paramref name="action"/> names the window in the log and is its own in the activity. <paramref name="given"/> gets what the user picked, nothing for a closed window.</summary>
    internal SystemWindow(Main ui, string action, ActivityResultContract contract, Action<Document[]> given)
    {
        this.ui = ui;
        this.action = action;
        this.given = given;
        launcher = ui.ActivityResultRegistry.Register(action, contract, this);
    }

    /// <summary>What a window for files of every kind is opened with.</summary>
    internal static Java.Lang.Object AnyFile => FromArray(new[] { AnyType })!;

    /// <summary>The files the user picks, none when the window is closed. The page that asked can be gone by then: use the one that is there.</summary>
    internal static Task<Document[]> Files() => Main.Shown?.FileWindow.Ask(AnyFile) ?? Task.FromResult<Document[]>([]);

    /// <summary>The path of the folder the user picks, or null when the window is closed or the folder cannot be used; the page then says why.</summary>
    internal static async Task<string?> Folder()
    {
        if (Main.Shown is not { } main || await main.FolderWindow.Ask(null) is not [var tree]) return null;
        try { return FolderAccess.FromTree(tree); }
        catch (Exception error) when (InlineFolderLoad.Expected(error))
        {
            // The text of a failure, or of its cause, can hold the folder's path, so the log gets only its kind.
            LogFiles.Result(nameof(FolderAccess.FromTree), ApiResult.Failed, detail: RunLog.FailureTag(error));
            Main.Shown?.Message(error is IOException or UnauthorizedAccessException ? error.Message : InlineFolderLoad.General);
            return null;
        }
    }

    /// <summary>Gives the one who waits what was picked.</summary>
    internal static void Answer(Document[] picked)
    {
        asked?.TrySetResult(picked);
        asked = null;
    }

    /// <summary>Opens the window; false when the phone has none.</summary>
    internal bool Open(Java.Lang.Object? input)
    {
        try { launcher.Launch(input); }
        catch (ActivityNotFoundException)
        {
            LogFiles.Result(action, ApiResult.Refused);
            return false;
        }
        LogFiles.Result(action, LogFiles.Requested);
        return true;
    }

    /// <summary>Writes to the log how many items a window gave.</summary>
    internal static void Log(string action, int count)
    {
        if (count == 0) LogFiles.Result(action, LogLine.Stopped);
        else LogFiles.Summary(action, count, 0);
    }

    /// <summary>Takes the answer of Android: one address, a list of them, or nothing.</summary>
    public void OnActivityResult(Java.Lang.Object? result)
    {
        Document[] picked = result switch
        {
            null => [],
            Document one => [one],
            _ => [.. new JavaList<Document>(result.Handle, JniHandleOwnership.DoNotTransfer).OfType<Document>()],
        };
        Log(action, picked.Length);
        given(picked);
    }

    private Task<Document[]> Ask(Java.Lang.Object? input)
    {
        Answer([]); // An earlier window that never answered has given nothing.
        var answer = asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Open(input))
        {
            ui.Message(ui.GetString(Resource.String.request_not_completed));
            Answer([]);
        }
        return answer.Task;
    }
}
