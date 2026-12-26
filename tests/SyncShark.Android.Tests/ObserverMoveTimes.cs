using System.Diagnostics;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

/// <summary>Measures how long the real observer takes to read a folder move while many folders are watched.</summary>
internal static class ObserverMoveTimes
{
    // The times are reported and never judged: only a lost observation fails.
    internal static async Task Run(Context context, Action<string> report)
    {
        // Even, so the moved folder ends each size under the name it had.
        const int moves = 10;
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        var pair = disk.Pair("pair", disk.Root, "", new([], []), "", "");
        var made = 1; // The root is watched too.
        foreach (var size in new[] { 100, 1_000, 10_000 })
        {
            var setUp = Stopwatch.StartNew();
            for (; made < size; made++) Directory.CreateDirectory(At("folder" + made));
            await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
            string? loss = null;
            observer.ObservationLost += (_, reason, _) => loss = reason;
            var rows = new List<LocalSeen>();
            await foreach (var batch in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) rows.AddRange(batch.Seen);
            setUp.Stop();
            // At the system's limit of watches the walk reports a folder a second time, as unread.
            var refused = rows.Where(r => r.Facts is { Size: < 0 }).Select(r => r.Path).ToHashSet();
            var watched = rows.Where(r => !refused.Contains(r.Path)).ToArray();
            // The folder watched last: finding it by its name passes all the others.
            string from = At(watched[^1].Path), to = At("moved");
            TimeSpan total = default, longest = default;
            var before = observer.Head();
            for (var move = 0; move < moves; move++)
            {
                Directory.Move(from, to);
                var start = Stopwatch.GetTimestamp();
                var after = observer.Head();
                var took = Stopwatch.GetElapsedTime(start);
                Check.Require(loss == null && after.NextUsn > before.NextUsn, "Lost the observation: " + (loss ?? "a move was not read"));
                total += took;
                if (took > longest) longest = took;
                before = after;
                (from, to) = (to, from);
            }
            report($"Folder moves: watched={watched.Length + 1} moves={moves} total={total.TotalMilliseconds:F2} ms longest={longest.TotalMilliseconds:F2} ms set-up={setUp.Elapsed.TotalSeconds:F1} s");
        }
    }
}
