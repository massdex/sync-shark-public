using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Folders beside each other in one folder that did not sync get states of their own: what one of them gets takes nothing from another.</summary>
internal static class ChoicesInOneFolderCheck
{
    private const string Top = "A", Keeps = "A/B", Respects = "A/C", Stays = "A/D";
    private const string KeptFile = Keeps + "/b", DeletedFile = Respects + "/x", OutFile = Stays + "/d";

    public static Task Run() => Check.All([
        new(nameof(EachFolderKeepsItsChoice), () => EachFolderKeepsItsChoice(Keeps, Respects)),
        new(nameof(EachFolderKeepsItsChoice) + " the other way round", () => EachFolderKeepsItsChoice(Respects, Keeps)),
        new(nameof(StartedRemovalEnds), StartedRemovalEnds)]);

    // One file in each folder is deleted on the PC while nothing there syncs. One Save then ticks two of the folders, each with its own choice.
    private static async Task EachFolderKeepsItsChoice(string first, string second)
    {
        await using var f = await SyncedPair.Synced(KeptFile, DeletedFile, OutFile);
        await Save(f, new FolderStateChange(Top, FolderStateChange.NotSynced));
        foreach (var file in new[] { KeptFile, DeletedFile, OutFile }) File.Delete(f.At(file));
        await Save(f, [.. new[] { first, second }.Select(path => new FolderStateChange(path, FolderStateChange.Synced, OneSide: path == Keeps ? FolderStateChange.Keep : FolderStateChange.Respect))]);
        Check.Require(f.Row(KeptFile)?.Base == null && f.Row(DeletedFile)?.Base != null && f.Row(OutFile)?.Base != null, "The choice for one folder took the records of another, or left its own");
        foreach (var range in f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs) await MovedIntoRangeCheck.Listed(f, range);
        await f.Turns();
        Check.Require(File.Exists(f.At(KeptFile)) && await f.InDropbox(KeptFile) != null, "Keep Everything did not bring the file back: " + string.Join(", ", f.sent));
        Check.Require(!File.Exists(f.At(DeletedFile)) && await f.InDropbox(DeletedFile) == null, "Respect Deletes did not take the deletion to Dropbox: " + string.Join(", ", f.sent));
        Check.Require(!File.Exists(f.At(OutFile)) && await f.InDropbox(OutFile) != null, "The folder that stays not synced changed: " + string.Join(", ", f.sent));
    }

    // The pair is paused after the first of two files has gone from the PC; the folder above is then set to Not synced, and the pair goes on.
    private static async Task StartedRemovalEnds()
    {
        const string other = Keeps + "/c"; string[] files = [KeptFile, other];
        await using var f = await SyncedPair.Synced(KeptFile, other, OutFile);
        await Save(f, new FolderStateChange(Keeps, FolderStateChange.DropboxOnly));
        PairRules Rules() => f.db.Pairs.Find(f.pair.Id)!.Rules;
        var removal = Rules().Removals.Single();
        int OnPc() => files.Count(file => File.Exists(f.At(file)));
        Task<int?> Remove(Func<bool> pending) => new Actor(f.pair, () => new(f.db.Pairs.Find(f.pair.Id)!), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, SettingsParser.Load(),
            new RepairChecks.Log(), TimeProvider.System, () => { }).RemoveAsync(removal, false, pending, default);
        Check.Require(await Remove(() => OnPc() == files.Length) == null && OnPc() == 1, "The removal did not stop partway");
        await Save(f, caughtUp: false, new FolderStateChange(Top, FolderStateChange.NotSynced));
        Check.Require(Rules().Removals.SequenceEqual([removal]) && files.All(file => f.Row(file)?.Base != null), "Not synced for the folder above ended the removal or took its records");
        Check.Require(await Remove(() => Rules().Removals.Contains(removal)) == 0 && !Directory.Exists(f.At(Keeps)), "The removal did not finish");
        foreach (var file in files) Check.Require(await f.InDropbox(file) != null, "The removal took the copy that stays: " + file);
        Check.Require(File.Exists(f.At(OutFile)), "The removal took a file beside its folder");
    }

    private static Task Save(SyncedPair f, params FolderStateChange[] changes) => Save(f, true, changes);
    // One Save as the host plans and stores it; a paused pair is never found caught up.
    private static Task Save(SyncedPair f, bool caughtUp, params FolderStateChange[] changes)
    {
        var rows = changes.Select(change => FolderStatePlan.Parse(change, SettingsParser.Load())).ToArray();
        var caught = rows.Where(_ => caughtUp).Select(row => PathNames.Key(row.Path)).ToHashSet();
        string[] beside = [.. new[] { Keeps, Respects, Stays }.Select(PathNames.Name)];
        return f.db.Pairs.SaveRulesAsync<int>(f.pair.Id, null, (pair, find, _) =>
        {
            var (rules, effects, _) = new FolderStatePlan(pair, find, DateTimeOffset.UtcNow).Apply(rows, new(caught, caught, _ => beside));
            return (rules, effects, 0);
        }, default);
    }
}
