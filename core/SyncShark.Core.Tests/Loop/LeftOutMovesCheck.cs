namespace SyncShark.Core.Tests.Loop;

/// <summary>Two left-out folders change their names in one write: both stay left out, whichever exclusion is stored first.</summary>
internal static class LeftOutMovesCheck
{
    public static Task Run() => Check.All([.. new Func<Task>[] { NameTakenOver, NamesSwapped, NameTakenOverStillInDropbox }.Select(check => new Check(check.Method.Name, check))]);

    // B gets the name C, and A gets the name B.
    private static Task NameTakenOver() => Moved(false, f => { Directory.Move(f.At("B"), f.At("C")); Directory.Move(f.At("A"), f.At("B")); });

    // A and B change names.
    private static Task NamesSwapped() => Moved(false, f =>
    {
        Directory.Move(f.At("B"), f.pc.At("aside")); Directory.Move(f.At("A"), f.At("B")); Directory.Move(f.pc.At("aside"), f.At("A"));
    });

    // As the first, but Dropbox still holds the old B: the name B stays left out for it as well.
    private static Task NameTakenOverStillInDropbox() => Moved(true, f => { Directory.Move(f.At("B"), f.At("C")); Directory.Move(f.At("A"), f.At("B")); });

    private static async Task Moved(bool synced, Action<SyncedPair> rename)
    {
        foreach (var rules in new string[][] { ["A", "B"], ["B", "A"] })
        {
            await using var f = await SyncedPair.Synced(synced ? ["B/f"] : []);
            foreach (var folder in rules) { Directory.CreateDirectory(f.At(folder)); File.WriteAllBytes(f.At(folder + "/f"), [1]); }
            await f.Exclude(rules);
            await f.Observe(f.Seen("A"), f.Seen("B"));
            rename(f);
            await f.Observe(f.Seen("A"), f.Seen("B"), f.Seen("C"));
            await f.Observe(f.Seen("A/f"), f.Seen("B/f"), f.Seen("C/f"));
            await f.Turns();
            await f.RequireSent([], synced ? ["B/f"] : []);
        }
    }
}
