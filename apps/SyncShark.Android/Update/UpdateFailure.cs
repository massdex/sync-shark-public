#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Android.App;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host;
using Runner = SyncShark.Host.Host;

namespace SyncShark.Android.Update;

/// <summary>Names the file, release, download, package and installer failures an update can meet; anything else is a fault in this app.</summary>
internal static class UpdateFailure
{
    internal static bool Explains(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or HttpRequestException or OperationCanceledException or JsonException or Java.IO.IOException
        or Java.Lang.SecurityException or Java.Lang.IllegalArgumentException or Java.Lang.IllegalStateException
        or global::Android.Database.SQLException or global::Android.Content.ActivityNotFoundException
        or global::Android.Content.PM.PackageManager.NameNotFoundException;

    // The tag names the exception and its thrower; the causes after it carry the text of each failure, which tells two of one kind apart.
    // The update code reads and writes only the app's own files, so that text names no folder of the user's.
    internal static void Log(string operation, Exception error) => LogLine.Result(AppLog, operation,
        error is OperationCanceledException ? ApiResult.Cancelled : ApiResult.Failed, detail: RunLog.FailureTag(error), error: error);

    // Returns the log the application opened at its start; it opens no second one.
    private static ILog AppLog => Runner.OpenAppLog(FolderAccess.DataRoot(Application.Context), default);
}
