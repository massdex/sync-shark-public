using Android.App;
using SyncShark.Android.Update;

namespace SyncShark.Android.Tests;

internal static class UpdateDownloadTests
{
    internal static async Task Run()
    {
        var release = new AndroidRelease(new Version(0, 10, 0), 100, new string('0', 64), null);
        var job = new UpdateJob(7, release, "file:///selected.apk", true);
        bool Matches(long id, string url, string destination) => job.Matches(id, url, destination, DownloadStatus.Successful);
        Check.Require(Matches(7, release.Url, job.Destination) && !Matches(8, release.Url, job.Destination) &&
            !Matches(7, release.Url, "other") && !Matches(7, "other", job.Destination), "Only selected row, source and destination");
        Check.Require(job.Matches(7, release.Url, null!, DownloadStatus.Pending) && !Matches(7, release.Url, null!), "File allocated on transfer only");
        var start = new UpdateDownloadState(7, DownloadStatus.Running, 0, -1, 1000, 1000);
        Check.Require(start.Pending && start.Fraction == null && start.Seconds == null, "Unknown length");
        var next = (start with { Total = 100, Bytes = 20, Sampled = 2000 }).Measure(start);
        Check.Require(next.Fraction == 0.2 && next.Rate == 20 && next.Seconds == 4, "Percent, speed and ETA");
        Check.Require((start with { Id = 8, Bytes = 20, Sampled = 2000 }).Measure(start).Rate == 0, "Do not mix job samples");
        Check.Require((start with { Bytes = 20, Sampled = 2000 }).Measure(UpdateDownloadState.Unavailable(job)).Rate == 0,
            "A sample without data is not the start of a speed measurement");
        Check.Require((next with { Bytes = -1 }).Fraction == 0 && (next with { Bytes = 101 }).Fraction == 1,
            "Display only the provider's bounded fraction");
        var advance = (next with { Bytes = 60, Sampled = 3000 }).Measure(next);
        Check.Require(advance.Rate == 27, "Blend a second advance with the previous rate");
        var stalled = new UpdateDownloadState(7, DownloadStatus.Paused, 20, 100, 1000, 46000).Measure(next);
        Check.Require(!(stalled with { Sampled = 45999 }).Stalled, "Do not signal a stall before the threshold");
        Check.Require(stalled.Pending && stalled.Stalled && stalled.Seconds == null, "Stall on the pending job");
        Check.Require(!(stalled with { Status = DownloadStatus.Failed }).Pending && (next with { Status = DownloadStatus.Successful }).Complete, "Terminal jobs stop polling");
        var complete = next with { Status = DownloadStatus.Successful };
        Check.Require(job.Launch(complete) && !job.Launch(start) && !job.Launch(complete with { Id = 8 }) &&
            !(job with { InstallWhenReady = false }).Launch(complete), "Only matching requested completion launches once");
        Check.Require(job.CanSubmit(job, true, true) && !job.CanSubmit(job with { Id = 8 }, true, true) &&
            !job.CanSubmit(job, false, true) && !job.CanSubmit(job, true, false), "Replaced, incomplete and denied jobs cannot commit");
        var failed = job with { Failed = true };
        Check.Require(!failed.CanSubmit(failed, true, true) && !failed.Launch(complete), "A failed selection cannot install");
        ReceivesCompletion(Application.Context);
        await Transfer(Application.Context);
    }

    private static DownloadManager Service => (DownloadManager)Application.Context.GetSystemService(Context.DownloadService)!;

    // Android's own download service, from start to removal, with a selection and record of this test only.
    private static async Task Transfer(Context context)
    {
        // The clearing under test removes every download of the package and every update file in its folder.
        var folder = context.GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath;
        Check.Require(Directory.GetFiles(folder, "*.apk").Length == 0, "An update file that is not of this test would be removed");
        using (var all = new DownloadManager.Query())
        using (var rows = Service.InvokeQuery(all)!) Check.Require(rows.Count == 0, "A download that is not of this test would be removed");
        using var disk = new TestStorage(context);
        var path = Path.Combine(disk.State, "updates.json");
        var offer = new AndroidRelease(new Version(9999, 0, 0), 100, new string('0', 64), "notes");
        new UpdateState(Latest: offer).Save(path);
        var updates = new UpdateSelection(path, new Version(0, 1, 0));
        var results = UpdateCheckTests.Results(nameof(UpdateDownload.Clear));
        var started = new List<long>();
        var written = new List<string>();
        UpdateJob Begin(UpdateSelection of, bool install)
        {
            UpdateDownload.Start(of, offer, install);
            started.Add(of.State.Job!.Id);
            return of.State.Job;
        }
        string Leftover()
        {
            var file = Path.Combine(folder, ResourceNames.NewId() + ".apk");
            File.WriteAllText(file, "");
            written.Add(file);
            return file;
        }
        try
        {
            var job = Begin(updates, false);
            Check.Require(UpdateState.Read(path).Job == job && job is { InstallWhenReady: false, Asset.Notes: null } &&
                UpdateDownload.Read(job)?.Id == job.Id && !UpdateDownload.Complete(updates, job), "Start saves the job of its own download");
            try { UpdateDownload.Start(updates, offer, false); throw new InvalidOperationException("Second download started"); }
            catch (InvalidDataException) { }
            UpdateDownload.Clear(updates, job);
            Check.Require(updates.State.Job == null && UpdateDownload.Read(job) == null && results().SequenceEqual(["ok|9999.0.0"]), "Clear removes the download and the job");
            job = Begin(updates, true);
            UpdateDownload.Fail(updates, job, 404);
            Check.Require(updates.State.Job is { Failed: true, InstallWhenReady: false } && UpdateDownload.Read(job) == null, "A failed choice stays, its download does not");
            await LeftOvers(updates, path, offer, Begin, Leftover);
        }
        finally
        {
            if (started.Count > 0) Service.Remove([.. started]);
            written.ForEach(File.Delete);
        }
        LateFailure(Path.Combine(disk.State, "replaced.json"), offer);
        LaunchOnce(Path.Combine(disk.State, "launch.json"), offer);
    }

    // Every return to the app follows the finished download again; the installer is started for the first sample only.
    private static void LaunchOnce(string path, AndroidRelease offer)
    {
        var updates = new UpdateSelection(path, new Version(0, 1, 0));
        var job = new UpdateJob(3, offer, "file:///ready.apk", true);
        updates.Select(null, job);
        var done = new UpdateDownloadState(job.Id, DownloadStatus.Successful, 100, 100, 1000, 1000);
        var launches = 0;
        // The app that is opened again reads the file as the first launch left it.
        foreach (var opened in new Func<UpdateSelection>[] { () => updates, () => updates, () => new(path, new Version(0, 1, 0)) })
            if (opened() is var seen && seen.Launch(seen.State.Job!, done)) launches++;
        Check.Require(launches == 1 && UpdateState.Read(path).Job is { InstallWhenReady: false, Id: 3 },
            "A finished download starts the installer exactly once, also after the app is opened again");
    }

    // The read of a cleared download fails only after another download was chosen and has finished.
    private static void LateFailure(string path, AndroidRelease offer)
    {
        var updates = new UpdateSelection(path, new Version(0, 1, 0));
        var old = new UpdateJob(1, offer, "file:///old.apk", true);
        var current = new UpdateJob(2, offer, "file:///current.apk", true);
        updates.Select(null, old);
        updates.Select(old, null);
        updates.Select(null, current);
        var ready = new UpdateDownloadState(current.Id, DownloadStatus.Successful, 100, 100, 1000, 1000);
        Check.Require(updates.Display(current, ready) && updates.Progress == ready, "The selected download is shown");
        Check.Require(!updates.Display(old, UpdateDownloadState.Unavailable(old)) && updates.Progress == ready,
            "A late failure of a cleared download leaves what is shown for the current one");
    }

    private static Task ClearLeftovers(UpdateSelection updates) => StageLimit.Run("the left-over updates are cleared", token => UpdateDownload.ClearLeftovers(updates).WaitAsync(token));

    // A start removes every left-over update, with or without a saved job, and finishes a clean-up that stopped after its selection was gone.
    private static async Task LeftOvers(UpdateSelection updates, string path, AndroidRelease offer, Func<UpdateSelection, bool, UpdateJob> begin, Func<string> leftover)
    {
        var removed = UpdateCheckTests.Results(nameof(UpdateDownload.ClearLeftovers));
        string Line(string file) => "ok|" + Path.GetFileName(file);
        var failed = updates.State.Job!;
        var stale = leftover();
        await ClearLeftovers(updates);
        Check.Require(updates.State.Job == failed && !File.Exists(stale), "A failed choice stays for Retry, its left-over files do not");
        Check.Require(removed().Contains(Line(stale)), "Each removed left-over file is logged");
        updates.Select(failed, null);
        var running = begin(updates, false);
        var busy = leftover();
        await ClearLeftovers(updates);
        Check.Require(updates.State.Job == running && UpdateDownload.Read(running) != null && File.Exists(busy), "A running download keeps the folder");
        var upgraded = new UpdateSelection(path, offer.Version);
        await ClearLeftovers(upgraded);
        Check.Require(upgraded.State.Job == null && UpdateDownload.Read(running) == null && !File.Exists(busy),
            "The first start of the downloaded version removes its job, its download and every other update file");
        Check.Require(removed().Contains("ok|" + running.Id) && removed().Contains(Line(busy)), "Each removed left-over download is logged");
        var again = new UpdateSelection(path, new Version(0, 1, 0));
        var orphan = begin(again, false);
        // The clean-up stopped after the selection was cleared: neither the saved record nor memory knows the download any more.
        new UpdateState(Latest: offer).Save(path);
        var stopped = leftover();
        var restarted = new UpdateSelection(path, offer.Version);
        await ClearLeftovers(restarted);
        Check.Require(restarted.State.Job == null && UpdateDownload.Read(orphan) == null && !File.Exists(stopped),
            "Without a saved job the next start finishes the clean-up");
        // The phone removed the download itself: its description stays for the user to clear, the files of others do not.
        again = new UpdateSelection(path, new Version(0, 1, 0));
        var vanished = begin(again, false);
        Service.Remove(vanished.Id);
        var unprotected = leftover();
        await ClearLeftovers(again);
        Check.Require(again.State.Job == vanished && !File.Exists(unprotected), "A download that is gone protects left-over files for ever");
        again.Select(vanished, null);
        await ChosenMeanwhile(again, begin, leftover);
    }

    // On the screen thread, as at each return to the app. Notices work done before the first wait, and a new download taken for a leftover.
    private static async Task ChosenMeanwhile(UpdateSelection updates, Func<UpdateSelection, bool, UpdateJob> begin, Func<string> leftover)
    {
        var late = leftover();
        var done = new TaskCompletionSource<UpdateJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        Application.SynchronizationContext.Post(async _ =>
        {
            try
            {
                var clearing = UpdateDownload.ClearLeftovers(updates);
                Check.Require(!clearing.IsCompleted && File.Exists(late), "The clearing did its work on the screen thread");
                var job = begin(updates, false);
                await clearing;
                done.SetResult(job);
            }
            catch (Exception error) { done.SetException(error); }
        }, null);
        var chosen = await StageLimit.Run("clearing beside a new download", token => done.Task.WaitAsync(token));
        Check.Require(updates.State.Job == chosen && UpdateDownload.Read(chosen) != null, "A download chosen while the clearing looked was removed");
        UpdateDownload.Clear(updates, chosen);
        await ClearLeftovers(updates);
        Check.Require(!File.Exists(late), "The next clearing left the file behind");
    }

    // The provider that sends the completion runs under another user ID, which reaches exported receivers only.
    private static void ReceivesCompletion(Context context)
    {
        using var completion = new Intent(DownloadManager.ActionDownloadComplete).SetPackage(context.PackageName);
        var receiver = context.PackageManager!.QueryBroadcastReceivers(completion, (global::Android.Content.PM.PackageInfoFlags)0)!.Single().ActivityInfo!;
        Check.Require(receiver.Exported, "The download provider must reach the completion receiver");
    }
}
