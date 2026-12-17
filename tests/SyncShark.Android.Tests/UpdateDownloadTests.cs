using Android.App;
using SyncShark.Android.Update;

namespace SyncShark.Android.Tests;

internal static class UpdateDownloadTests
{
    internal static Task Run()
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
        return Task.CompletedTask;
    }
}
