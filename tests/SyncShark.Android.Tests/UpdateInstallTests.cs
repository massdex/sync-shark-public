using System.Security.Cryptography;
using Android.App;
using Android.Content.PM;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Android.Update;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Tests;

internal static class UpdateInstallTests
{
    // Android's answer reaches the app's own log; an answer for another session changes nothing.
    private static void Answers()
    {
        var results = UpdateCheckTests.Results(nameof(UpdateInstallResult));
        using var receiver = new UpdateInstallResult();
        using var reply = new Intent();
        reply.PutExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        receiver.OnReceive(global::Android.App.Application.Context, reply);
        Check.Require(results().Length == 0, "An answer without our session is ignored");
        reply.PutExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Success);
        receiver.OnReceive(global::Android.App.Application.Context, reply);
        Check.Require(results().SequenceEqual(["Success|"]), "An installed update is logged");
    }

    /// <summary>A finished download as Android records it, made from a file of this test and never transferred.</summary>
    private sealed class Finished : IDisposable
    {
        private readonly DownloadManager service = (DownloadManager)Application.Context.GetSystemService(Context.DownloadService)!;
        private readonly Java.IO.File file;
        internal static readonly byte[] Bytes = [1, 2, 3];
        internal UpdateJob Job { get; }

        internal Finished()
        {
            var folder = Application.Context.GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads)!.CanonicalFile!;
            file = new Java.IO.File(folder, Guid.NewGuid().ToString("N") + ".apk");
            File.WriteAllBytes(file.AbsolutePath, Bytes);
            var asset = new AndroidRelease(new Version(9999, 0, 0), Bytes.Length, Convert.ToHexString(SHA256.HashData(Bytes)), null);
            var id = service.AddCompletedDownload(nameof(Finished), nameof(Finished), false, "application/vnd.android.package-archive",
                file.AbsolutePath, Bytes.Length, true, global::Android.Net.Uri.Parse(asset.Url), null!);
            Job = new UpdateJob(id, asset, global::Android.Net.Uri.FromFile(file)!.ToString()!, false);
        }

        internal void Remove() => service.Remove(Job.Id);

        public void Dispose()
        {
            Remove();
            File.Delete(file.AbsolutePath);
            file.Dispose();
        }
    }

    private static async Task Refused(Func<Task> step, string what)
    {
        try { await step(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Accepted: " + what);
    }

    private static UpdateSelection Selection(TestStorage disk) => new(Path.Combine(disk.State, "updates.json"), new Version(0, 1, 0));

    // Neither a file with other bytes nor one that is no package of this app reaches Android's installer.
    private static async Task RefusesDownload(Context context)
    {
        using var disk = new TestStorage(context);
        using var download = new Finished();
        var updates = Selection(disk);
        var job = download.Job;
        updates.Select(null, job);
        Check.Require(UpdateDownload.Complete(updates, job), "The finished download belongs to the job");
        var submitted = 0;
        Task Verify(UpdateJob candidate) => StageLimit.Run("the check of the download", token => UpdateArtifact.Verify(updates, candidate, _ => { submitted++; return Task.CompletedTask; }, token));
        await Refused(() => Verify(job), "a file that is no package");
        var changed = job with { Asset = job.Asset with { Digest = new string('0', SHA256.HashSizeInBytes * 2) } };
        // The download itself is still good here, so only the selection can refuse it; the bytes of these files would be refused later in any case.
        Check.Require(!UpdateDownload.Complete(updates, changed), "A job that is not the selected one passed for complete");
        await Refused(() => Verify(changed), "a job that is not the selected one");
        updates.Select(job, changed);
        await Refused(() => Verify(changed), "bytes of another release");
        Check.Require(submitted == 0 && !Directory.EnumerateFiles(context.CacheDir!.AbsolutePath, "*.apk").Any(), "A refused update was submitted or left its copy");
    }

    // The session is written but never committed, and nothing of it stays. This app may not install packages either, so it does not show that the missing
    // download alone refuses the session; UpdateDownloadTests.Run asks CanSubmit for each condition by itself.
    private static async Task WithdrawsSession(Context context)
    {
        using var disk = new TestStorage(context);
        using var download = new Finished();
        var updates = Selection(disk);
        updates.Select(null, download.Job);
        download.Remove();
        var installer = context.PackageManager!.PackageInstaller;
        var sessions = installer.MySessions.Count;
        using var bytes = new MemoryStream(Finished.Bytes);
        await Refused(() => StageLimit.Run("the session is refused", token => UpdateInstallerSession.Submit(updates, download.Job, bytes, token)), "a session without its download");
        Check.Require(updates.State.Job == download.Job && installer.MySessions.Count == sessions,
            $"A refused session stayed open or selected: session {updates.State.Job?.Session}, sessions {sessions} before, {installer.MySessions.Count} after");
    }

    // Selects a job in the app's own file and returns the one that was selected. The app writes that file on its main thread only, so a test does too.
    private static UpdateJob? Choose(Instrumentation runner, UpdateJob? job)
    {
        UpdateJob? before = null;
        runner.RunOnMainSync(() =>
        {
            var updates = UpdateSelection.Current;
            before = updates.State.Job;
            updates.Select(before, job);
        });
        return before;
    }

    // These two act on the app's own selection, which is put back afterwards.
    private static async Task OwnSelection(Instrumentation runner, Context context)
    {
        using var download = new Finished();
        var before = Choose(runner, download.Job);
        try
        {
            await RefusesCompletion(context, UpdateSelection.Current, download.Job);
            RefusedByAndroid(runner, context, UpdateSelection.Current, download.Job);
        }
        finally { Choose(runner, before); }
    }

    // Android reports the finished download; a file that is no package gets a line in the log and no notice.
    private static async Task RefusesCompletion(Context context, UpdateSelection updates, UpdateJob job)
    {
        var results = UpdateCheckTests.Results(nameof(UpdateDownloadReceiver));
        var downloads = UpdateCheckTests.Results(nameof(UpdateDownload));
        async Task Report(long id)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var last = new Answered(done);
            using var intent = new Intent(context, typeof(UpdateDownloadReceiver)).SetAction(DownloadManager.ActionDownloadComplete)!
                .PutExtra(DownloadManager.ExtraDownloadId, id)!;
            context.SendOrderedBroadcast(intent, null, last, null, Result.Ok, null, null);
            await StageLimit.Run(nameof(RefusesCompletion), token => done.Task.WaitAsync(token));
        }
        await Report(job.Id + 1);
        Check.Require(results().Length == 0, "Another app's download is ignored");
        await Report(job.Id);
        // The broadcast ends before the check of the file does.
        await StageLimit.Run("the check of the download", async token => {
            while (results().Length == 0) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
        });
        var notices = (NotificationManager)context.GetSystemService(Context.NotificationService)!;
        Check.Require(downloads().SequenceEqual([ApiResult.Ok + "|" + job.Asset.Version]) &&
            results().Single().StartsWith("failed|" + nameof(InvalidDataException), StringComparison.Ordinal) && updates.State.Job == job &&
            !notices.GetActiveNotifications()!.Any(notice => notice.Tag == "app-updates"), "A download that is no package was offered");
    }

    private sealed class Answered(TaskCompletionSource done) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => done.TrySetResult();
    }

    // Android's refusal of the job's own session is logged and frees the job for another try.
    private static void RefusedByAndroid(Instrumentation runner, Context context, UpdateSelection updates, UpdateJob job)
    {
        const int session = 7;
        var results = UpdateCheckTests.Results(nameof(UpdateInstallResult));
        var bound = job with { Session = session };
        runner.RunOnMainSync(() => updates.Select(job, bound));
        using var receiver = new UpdateInstallResult();
        using var reply = new Intent();
        reply.PutExtra(PackageInstaller.ExtraSessionId, session);
        reply.PutExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.FailureAborted);
        reply.PutExtra(PackageInstaller.ExtraStatusMessage, "declined");
        runner.RunOnMainSync(() => receiver.OnReceive(context, reply));
        Check.Require(results().Length == 0 && updates.State.Job == bound, "An answer for another download changes nothing");
        reply.PutExtra(DownloadManager.ExtraDownloadId, job.Id);
        runner.RunOnMainSync(() => receiver.OnReceive(context, reply));
        Check.Require(results().SequenceEqual([nameof(PackageInstallStatus.FailureAborted) + "|declined"]) && updates.State.Job == job,
            "A refused installation is logged and can be tried again");
    }

    /// <summary>The install screen says that a download other than the selected one cannot be verified, and submits nothing.</summary>
    internal static async Task Screen(Instrumentation runner)
    {
        // A screen that brings the app to the front starts the clearing of old downloads, and nothing here can wait for its end. It leaves a selected
        // download alone, so this one is selected before the first screen opens and until the last one is told to close.
        using var download = new Finished();
        var before = Choose(runner, download.Job);
        try
        {
            var results = UpdateCheckTests.Results(nameof(UpdateInstallActivity));
            using var intent = UpdateInstallActivity.For(runner.TargetContext!, -1).AddFlags(ActivityFlags.NewTask)!;
            var screen = UiWait.Start<UpdateInstallActivity>(runner, intent);
            try
            {
                var refusal = screen.GetString(Resource.String.update_verify_failed);
                await UiWait.Rendered(runner, screen, () => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>()
                    .Any(view => view.Id == global::Android.Resource.Id.Message && view.IsShown && view.Text == refusal), "refused update");
                Check.Require(results().Single().StartsWith("failed|" + nameof(InvalidDataException), StringComparison.Ordinal) && UpdateInstallResult.Owner == null,
                    "A download other than the selected one was taken on");
            }
            finally { runner.RunOnMainSync(screen.Finish); }
            await AsksPermission(runner, download.Job);
        }
        finally { Choose(runner, before); }
    }

    // Android's page for the permission is one line in the log, and its refusal another. Notices a second line for the same page.
    private static async Task AsksPermission(Instrumentation runner, UpdateJob job)
    {
        Check.Require(!runner.TargetContext!.PackageManager!.CanRequestPackageInstalls(), "This check needs an app that may not install packages");
        using var pages = new IntentFilter(global::Android.Provider.Settings.ActionManageUnknownAppSources);
        pages.AddDataScheme("package");
        var page = runner.AddMonitor(pages, new Instrumentation.ActivityResult(Result.Canceled, null), true)!;
        UpdateInstallActivity? screen = null;
        try
        {
            var opened = UpdateCheckTests.Results(nameof(FolderAccess.OpenSettings));
            var asked = UpdateCheckTests.Results("PermissionRequest");
            using var intent = UpdateInstallActivity.For(runner.TargetContext!, job.Id).AddFlags(ActivityFlags.NewTask)!;
            screen = UiWait.Start<UpdateInstallActivity>(runner, intent);
            var refusal = screen.GetString(Resource.String.update_allow);
            await UiWait.Rendered(runner, screen, () => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>()
                .Any(view => view.Id == global::Android.Resource.Id.Message && view.IsShown && view.Text == refusal), "refused permission");
            Check.Require(page.Hits == 1 && opened().SequenceEqual([LogLine.Requested + "|"]) && asked().SequenceEqual([ApiResult.Refused + "|"]),
                "The request for the permission is not in the log once: " + string.Join(" / ", opened().Concat(asked())));
        }
        finally
        {
            runner.RemoveMonitor(page);
            if (screen != null) runner.RunOnMainSync(screen.Finish);
        }
    }

    private static void KeepsTurnedScreen(Context context)
    {
        using var screen = new ComponentName(context, Java.Lang.Class.FromType(typeof(UpdateInstallActivity)));
        var kept = context.PackageManager!.GetActivityInfo(screen, (PackageInfoFlags)0)!.ConfigChanges;
        const ConfigChanges turned = ConfigChanges.Orientation | ConfigChanges.ScreenSize;
        Check.Require((kept & turned) == turned, "Turning the phone must not end the check of an update");
    }

    internal static async Task Run(Instrumentation runner)
    {
        Answers();
        KeepsTurnedScreen(global::Android.App.Application.Context);
        await RefusesDownload(Application.Context);
        await WithdrawsSession(Application.Context);
        await OwnSelection(runner, Application.Context);
        const string package = "io.massdex.syncshark";
        bool Accept(string name, long next, string[] signers) => UpdatePackageVerifier.Accepts(package, 1000, ["A", "B"], name, next, signers);
        Check.Require(Accept(package, 1001, ["B", "A"]), "Current signer set order");
        Check.Require(!Accept("other", 1001, ["A", "B"]) && !Accept(package, 1000, ["A", "B"]) &&
            !Accept(package, 999, ["A", "B"]) && !Accept(package, 1001, ["A"]) && !Accept(package, 1001, ["A", "C"]) &&
            !UpdatePackageVerifier.Accepts(package, 1000, [], package, 1001, []), "Package, higher code and same nonempty signers required");
        byte[] bytes = [1, 2, 3];
        var asset = new AndroidRelease(new Version(0, 1, 1), bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), null);
        using var source = new MemoryStream(bytes);
        using var target = new MemoryStream();
        await StageLimit.Run("the update is copied", token => UpdateArtifact.Copy(source, target, asset, token));
        Check.Require(target.ToArray().SequenceEqual(bytes), "Exact submitted bytes");
        foreach (var (input, proof) in new[] { (bytes[..^1], asset), (new byte[] { 1, 3, 2 }, asset), (bytes, asset with { Size = 4 }) })
        {
            using var changed = new MemoryStream(input);
            try { await StageLimit.Run("the update is copied", token => UpdateArtifact.Copy(changed, Stream.Null, proof, token)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Changed or incomplete APK accepted");
        }
    }
}
