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
        string[] expected = [LogLine.Of("Observation", "Observed", leaf, id + " watcher", "Delete"),
            LogLine.Of("Observation", "Recorded", leaf, id + " watcher", "Absent"),
            LogLine.Of("Observation", "DecisionStart", leaf, id + " decision", "Compare"),
            LogLine.Of("Observation", "DecisionEnd", leaf, id + " decision", "DeleteRemote")];
        var matched = 0;
        foreach (var path in Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern))
        {
            matched = 0;
            foreach (var line in File.ReadLines(path))
                if (line.EndsWith(LogLine.FieldSeparator + expected[matched], StringComparison.Ordinal) && ++matched == expected.Length) return;
        }
        throw new InvalidDataException("Missing ordered local-delete trace: " + expected[matched]);
    }
}
