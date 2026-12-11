namespace SyncShark.Android.Tests;

/// <summary>Only the first remote changes. The second pair must follow the phone effect without a repair.</summary>
internal static class OverlapObserverTests
{
    internal enum Change { DeleteFile, MoveFile, DeleteFolder }

    internal static async Task Run(Context context, Change change)
    {
        await using var world = new TestHost(context);
        const string first = "first", second = "second", source = "before", target = "after";
        await world.Open();
        await world.Add(first, "/left");
        await world.Add(second, "/right", world.Accounts[first]);
        var local = Path.Combine(world.Parent, source);
        if (change == Change.DeleteFolder) Directory.CreateDirectory(local);
        else File.WriteAllText(local, source);
        await world.Start();
        await world.Settle();
        var left = world.Accounts[first];
        var right = world.Accounts[second];
        var old = (await right.ReadOneAsync("/right/before", default)).Facts;
        Check.Require(old != null && (await left.ReadOneAsync("/left/before", default)).Facts != null, "Both pairs must have the source before the change");
        int walks = RepairStarts(world);
        if (change == Change.MoveFile) left.User.Move("/left/before", "/left/after");
        else left.User.Delete("/left/before");
        await WaitForRemote(right, change);
        Check.Require(!Path.Exists(local), "First pair did not remove the old phone path");
        if (change == Change.MoveFile)
        {
            Check.Require(File.ReadAllText(Path.Combine(world.Parent, target)) == source, "First pair did not move the phone file");
            Check.Require((await right.ReadOneAsync("/right/after", default)).Facts?.Id == old!.Id, "Second pair did not preserve the remote file ID");
        }
        else if (change == Change.DeleteFile)
            Check.Require(Directory.EnumerateFiles(Path.Combine(world.Disk.State, ResourceNames.RootBinFolder), source, SearchOption.AllDirectories)
                .Any(file => File.ReadAllText(file) == source), "Deleted phone version missing from the private bin");
        Check.Require((await right.ReadOneAsync("/right/before", default)).Facts == null, "Second pair retained the old remote path");
        Check.Require(RepairStarts(world) == walks, "A repair walk ran after the change");
    }

    // Wait only on Dropbox. A snapshot and its cursor describe the same instant, so a wake cannot be missed.
    private static async Task WaitForRemote(FakeDropbox right, Change change)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        while (true)
        {
            var (entries, cursor) = right.Snapshot("/right");
            if (!entries.Any(e => e.Path == "/right/before") &&
                (change != Change.MoveFile || entries.Any(e => e.Path == "/right/after"))) return;
            await right.WaitForChangeAsync(cursor, timeout.Token);
        }
    }

    private static int RepairStarts(TestHost world) => Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern)
        .SelectMany(File.ReadAllLines).Count(line => line.Contains(nameof(TextKey.StageRepair), StringComparison.Ordinal) &&
            line.EndsWith(LogLine.FieldSeparator + LogLine.InProgressOutcome, StringComparison.Ordinal));
}
