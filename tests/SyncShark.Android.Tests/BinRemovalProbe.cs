using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Android.App;
using Android.OS;

namespace SyncShark.Android.Tests;

/// <summary>Measures moving one flat folder to the private bin: allocation, open descriptors and time. Reports numbers; never judges them.</summary>
internal static class BinRemovalProbe
{
    /// <summary>Status key; each report appears in the raw instrumentation output as "INSTRUMENTATION_STATUS: L3A10-PROBE=".</summary>
    internal const string Prefix = "L3A10-PROBE";
    private const string DescriptorFolder = "/proc/self/fd";
    // The two flat-folder sizes the L3A-10 baseline/candidate comparison asks for.
    private static readonly int[] Sizes = [1000, 4000];

    internal static Task Run(Instrumentation host)
    {
        foreach (var count in Sizes)
        {
            var report = new Bundle();
            report.PutString(Prefix, Measure(host.TargetContext!, count));
            host.SendStatus(0, report);
        }
        return Task.CompletedTask;
    }

    private static string Measure(Context context, int count)
    {
        using var disk = new TestStorage(context);
        var pair = disk.Pair("pair", disk.Root, "/pair", new([], []), "root", "ns");
        const string folder = "flat";
        var full = Directory.CreateDirectory(Path.Combine(disk.Root, folder)).FullName;
        for (var i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(full, i.ToString(CultureInfo.InvariantCulture)), [1]);
        var facts = disk.Files.Read(pair, folder)!;
        var pump = new Pump();
        var processBefore = GC.GetTotalAllocatedBytes(precise: true);
        var threadBefore = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        pump.Run(() => disk.Files.Recycle(pair, folder, facts, CancellationToken.None));
        timer.Stop();
        var thread = GC.GetAllocatedBytesForCurrentThread() - threadBefore - pump.SamplingBytes;
        var process = GC.GetTotalAllocatedBytes(precise: true) - processBefore - pump.SamplingBytes;
        Check.Require(!Directory.Exists(full), Prefix);
        return string.Create(CultureInfo.InvariantCulture,
            $"files={count} threadAllocatedBytes={thread} processAllocatedBytes={process} fdBefore={pump.Before} fdPeak={pump.Peak} fdSamples={pump.Samples} elapsedMs={timer.ElapsedMilliseconds}");
    }

    /// <summary>Runs every continuation of the removal on the calling thread, so its allocations count there, and samples descriptors after each one.</summary>
    private sealed class Pump : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
        internal int Before { get; private set; }
        internal int Peak { get; private set; }
        internal int Samples { get; private set; }
        internal long SamplingBytes { get; private set; }

        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));

        internal void Run(Func<Task> work)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                Before = Sample();
                var task = work();
                task.ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in queue.GetConsumingEnumerable())
                {
                    callback(state);
                    Sample();
                }
                task.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(previous); }
        }

        // The sampling's own allocations are excluded from the reported totals.
        private int Sample()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var open = Directory.EnumerateFileSystemEntries(DescriptorFolder).Count();
            SamplingBytes += GC.GetAllocatedBytesForCurrentThread() - before;
            Samples++;
            Peak = Math.Max(Peak, open);
            return open;
        }
    }
}
