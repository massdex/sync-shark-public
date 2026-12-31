using System.Diagnostics;

namespace SyncShark.Cases.Tests.Activity;

/// <summary>Reports what the Activity index reads and spends. Each line is written only after the measured work is proved; its process totals are observations.</summary>
internal static class ActivityIndexCost
{
    private const int Small = 10_000, Large = 100_000, Logs = 10; // The sizes the measurement was ordered for.

    private static TimeSpan Processor() { using var process = Process.GetCurrentProcess(); return process.TotalProcessorTime; }

    private static async Task<string> Count(string name, Func<long> bytesRead, Func<Task> work)
    {
        var (bytes, processor, clock) = (bytesRead(), Processor(), Stopwatch.StartNew());
        await work();
        clock.Stop();
        var (read, spent) = (bytesRead() - bytes, Processor() - processor);
        return FormattableString.Invariant($"ACTIVITY {name}: read={read} ms={clock.Elapsed.TotalMilliseconds:F0} cpuMs={spent.TotalMilliseconds:F0}");
    }

    internal static async Task Misses(string folder, ILocalFiles local, Func<long> bytesRead, Action<string> report)
    {
        // The first pair compiles and loads the reader.
        foreach (var (rows, warm) in new[] { (Small, false), (Small, true), (Large, true) })
        {
            var root = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
            var cases = new ActivityIndexCases(root, local);
            var log = cases.NewLog();
            await File.WriteAllTextAsync(log, cases.Rows("item", rows));
            await cases.Build();
            Check.Require(cases.Copies().Length == 1, "No index was built");
            var (length, copy) = (new FileInfo(log).Length, new FileInfo(log + ResourceNames.ActivitySuffix).Length);
            foreach (var use in new[] { false, true })
                report(await Count($"miss rows={rows} log={length} copy={copy} index={use} warm={warm}", bytesRead, () => cases.Miss(rows, use)));
        }
    }

    internal static async Task Starts(string folder, ILocalFiles local, Func<long> bytesRead, Action<string> report)
    {
        var cases = new ActivityIndexCases(folder, local);
        for (int i = 0; i < Logs; i++) await File.WriteAllTextAsync(cases.NewLog(), cases.Rows("item", Small));
        Check.Require(!cases.Logs().Any(log => File.Exists(log + ResourceNames.ActivitySuffix)), "The fixture already had an index");
        var fresh = await Count($"start logs={Logs} rows={Small} new", bytesRead, cases.Build);
        var built = cases.Copies();
        Check.Require(built.Length == Logs, "Not every log was indexed");
        await cases.Miss(Logs * Small, indexed: true);
        report(fresh);
        cases.Restart();
        var unchanged = await Count($"start logs={Logs} rows={Small} unchanged", bytesRead, cases.Build);
        Check.Require(cases.Copies().SequenceEqual(built), "The restart built an index again instead of reusing it");
        await cases.Miss(Logs * Small, indexed: true);
        report(unchanged);
    }
}
