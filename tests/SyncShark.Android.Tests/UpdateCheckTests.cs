using System.Net.Http;
using SyncShark.Android.Update;

namespace SyncShark.Android.Tests;

internal static class UpdateCheckTests
{
    internal static async Task Run(Context context)
    {
        using var foreground = new UpdateForeground();
        Check.Require(foreground.Enter() && !foreground.Enter(), "Internal navigation must not check twice");
        foreground.Leave(false);
        foreground.Leave(true);
        Check.Require(!foreground.Enter(), "Configuration recreation is not a foreground return");
        foreground.Leave(false);
        Check.Require(foreground.Enter(), "Return directly to another screen checks again");
        using var handler = new AndroidReleaseFeedTests { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var client = new HttpClient(handler);
        var feed = new AndroidReleaseFeed(client);
        using var disk = new TestStorage(context);
        var path = Path.Combine(disk.State, "updates.json");
        var installed = new Version(0, 9, 0);
        var check = new UpdateCheck(path, feed, installed);
        var phases = new HashSet<int>();
        check.Changed += () => { if (check.Phase is int phase) phases.Add(phase); };
        var feedback = new List<int>();
        var first = check.Run();
        await check.Run(feedback.Add);
        Check.Require(handler.Count == 1 && UpdateState.Read(path).Attempt != null && !first.IsCompleted, "One check, stamped before reply");
        handler.Hold.SetResult();
        await first;
        Check.Require(phases.Count == 2 && !check.Phase.HasValue && feedback.Count == 0, "Phases and single-flight manual entry");
        var offer = check.State.Offer(installed)!;
        Check.Require(offer.Version == new Version(0, 10, 0), "Strictly newer offer");
        var download = new UpdateJob(5, offer, "file:///download.apk", true);
        check.Select(null, download);
        Check.Require(UpdateState.Read(path).Job == download, "Selection must survive restart");
        var restored = Path.Combine(disk.State, "fresh.json");
        Check.Require(UpdateState.Read(restored).Job == null, "A fresh installation has no selected job");
        handler.Fault = "offline";
        await check.Run();
        await check.Run(feedback.Add, new CancellationToken(true));
        Check.Require(feedback.Count == 0 && handler.Count == 4, "No throttle, no feedback after leaving");
        await check.Run(feedback.Add);
        var reopened = new UpdateCheck(path, feed, installed);
        Check.Require(feedback.Single() == Resource.String.update_network && reopened.State.Offer(installed) == offer, "Failure retains last success");
        handler.Fault = "";
        foreach (var version in new[] { offer.Version, new Version(1, 0, 0) })
        {
            var current = new UpdateCheck(path, feed, version);
            feedback.Clear();
            await current.Run(feedback.Add);
            Check.Require(current.State.Offer(version) == null && feedback.Single() == Resource.String.update_current, "Manual equal or older");
        }
    }
}
