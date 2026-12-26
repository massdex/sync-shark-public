using System.Net.Http;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Android.Update;

namespace SyncShark.Android.Tests;

internal static class UpdateCheckTests
{
    // Only complete lines of the process log appended after this call, never a pair's log: the outcome and the detail, with action also the word between them.
    internal static Func<string[]> Results(string operation, bool action = false)
    {
        var root = ResourceNames.LogDirectory(FolderAccess.DataRoot(global::Android.App.Application.Context));
        IEnumerable<string> Logs() => Directory.Exists(root) ? Directory.EnumerateFiles(root, ResourceNames.LogPattern)
            .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), ResourceNames.IdFormat, out _)) : [];
        var offsets = Logs().ToDictionary(path => path, path => new FileInfo(path).Length);
        return () => Logs().SelectMany(Appended).Where(line => line.Length == LogLine.RecordFieldCount && line[2] == operation)
            .Select(line => line[5] + "|" + (action ? line[3] + "|" : "") + line[4]).ToArray();

        IEnumerable<string[]> Appended(string path)
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Position = offsets.GetValueOrDefault(path);
            using var reader = new StreamReader(file);
            while (reader.ReadLine() is {} line) yield return line.Split(LogLine.FieldSeparator);
        }
    }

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
        var updates = new UpdateSelection(path, installed);
        var check = new UpdateCheck(updates, feed);
        var phases = new HashSet<int>();
        check.Changed += () => { if (check.Phase is int phase) phases.Add(phase); };
        var feedback = new List<int>();
        var results = Results(nameof(UpdateCheck));
        var first = check.Run();
        await check.Run(feedback.Add);
        var started = UpdateState.Read(path);
        Check.Require(handler.Count == 1 && started is { Attempt: not null, Latest: null } && !first.IsCompleted, "One check, its time saved before its answer");
        handler.Hold.SetResult();
        await first;
        Check.Require(phases.Count == 2 && !check.Phase.HasValue && feedback.Count == 0, "Phases and single-flight manual entry");
        Check.Require(results().SequenceEqual(["ok|0.10.0"]), "A finished check is logged with its release");
        Check.Require(UpdateState.Read(path).Attempt == started.Attempt, "An answer keeps the time its check started");
        var offer = updates.State.Offer(installed)!;
        Check.Require(offer.Version == new Version(0, 10, 0), "Strictly newer offer");
        var download = new UpdateJob(5, offer, "file:///download.apk", true);
        updates.Select(null, download);
        Check.Require(UpdateState.Read(path).Job == download, "Selection must survive restart");
        var restored = Path.Combine(disk.State, "fresh.json");
        Check.Require(UpdateState.Read(restored).Job == null, "A fresh installation has no selected job");
        handler.Fault = "offline";
        await check.Run();
        await check.Run(feedback.Add, new CancellationToken(true));
        Check.Require(feedback.Count == 0 && handler.Count == 4, "No throttle, no feedback after leaving");
        await check.Run(feedback.Add);
        var reopened = new UpdateSelection(path, installed);
        Check.Require(feedback.Single() == Resource.String.update_network && reopened.State.Offer(installed) == offer && reopened.State.Attempt > started.Attempt,
            "A failed check keeps the last answer and saves its own time");
        Check.Require(results().Length == 4 && results()[1..].All(line => line.StartsWith("failed|" + nameof(HttpRequestException), StringComparison.Ordinal)),
            "Each failed check is logged with its cause");
        handler.Fault = "";
        foreach (var version in new[] { offer.Version, new Version(1, 0, 0) })
        {
            var current = new UpdateSelection(path, version);
            feedback.Clear();
            await new UpdateCheck(current, feed).Run(feedback.Add);
            Check.Require(current.State.Offer(version) == null && feedback.Single() == Resource.String.update_current, "Manual equal or older");
        }
        Check.Require(!UpdateFailure.Explains(new InvalidOperationException()) && !UpdateFailure.Explains(new Java.Lang.NullPointerException()),
            "A fault in this app is not an update failure");
        var causes = Results(nameof(UpdateFailure));
        UpdateFailure.Log(nameof(UpdateFailure), new IOException("first cause"));
        UpdateFailure.Log(nameof(UpdateFailure), new IOException("outer", new IOException("second cause")));
        var told = causes();
        Check.Require(told.Length == 2 && told[0] != told[1] && told[0].Contains("first cause", StringComparison.Ordinal) &&
            told[1].Contains("second cause", StringComparison.Ordinal), "Two failures of one kind from one place can be told apart in the log");
    }
}
