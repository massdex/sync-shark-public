namespace SyncShark.Android.Tests;

internal static class ObserverTraceTests
{
    internal static async Task Delete(TestHost world)
    {
        const string id = "pair", leaf = "deleted.txt";
        await world.Open(); await world.Add(id);
        var file = Path.Combine(world.Parent, leaf);
        File.WriteAllText(file, leaf);
        await world.Start(); await world.Settle();
        File.Delete(file);
        await world.Settle(); await world.Stop();
        string[] expected = [LogLine.Of("Stage", "Observed", leaf, id + " watcher", "Delete"),
            LogLine.Of("Stage", "Recorded", leaf, id + " watcher", "Absent"),
            LogLine.Of("Stage", "DecisionStart", leaf, id + " decision", "Compare"),
            LogLine.Of("Stage", "DecisionEnd", leaf, id + " decision", "DeleteRemote")];
        RequireSequence(world, expected);
    }

    internal static async Task Rename(TestHost world)
    {
        const string id = "pair", old = "old.txt", next = "new.txt";
        await world.Open(); await world.Add(id);
        File.WriteAllText(Path.Combine(world.Parent, old), old);
        await world.Start(); await world.Settle();
        File.Move(Path.Combine(world.Parent, old), Path.Combine(world.Parent, next));
        await world.Settle(); await world.Stop();
        RequireSequence(world, [LogLine.Of("Stage", "Observed", old, id + " watcher", "MovedFrom"),
            LogLine.Of("Stage", "Observed", next, id + " watcher", "MovedTo"),
            LogLine.Of("Stage", "Recorded", next, id + " watcher", "Present"),
            LogLine.Of("Stage", "DecisionStart", next, id + " decision", "MoveMatch"),
            LogLine.Of("Stage", "DecisionEnd", next, id + " decision", "MoveRemote")]);
    }

    private static void RequireSequence(TestHost world, string[] expected)
    {
        var matched = 0;
        foreach (var path in Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern))
        {
            matched = 0;
            foreach (var line in File.ReadLines(path))
                if (line.EndsWith(LogLine.FieldSeparator + expected[matched], StringComparison.Ordinal) && ++matched == expected.Length) return;
        }
        throw new InvalidDataException("Missing ordered observation trace: " + expected[matched]);
    }
}
