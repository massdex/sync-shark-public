using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>The shared pair-editor and folder-picker rules as another client (a phone) uses them.</summary>
public sealed class SharedEditorTests
{
    [Fact]
    public void Preview_must_answer_and_offer_the_requested_state()
    {
        var state = FolderStateChange.NotSynced;
        FolderStateOutcome row = new("A", state, state, false, state, FolderStateOutcome.None, null, null, FolderStateOutcome.NotKnown, [state], []);
        FolderStateChange[] request = [new("A", state)];
        Assert.Equal(row, FolderChangeBatch.Match([row], request, "phone").Single());
        foreach (var stale in new[] { row with { State = FolderStateChange.Synced }, row with { Reachable = [] } })
            Refused(ApiResult.Stale, () => FolderChangeBatch.Match([stale], request, "phone").Single());
        Refused(ApiResult.Malformed, () => FolderChangeBatch.Match([], request, "phone").Single());
        Refused(ApiResult.Malformed, () => FolderChangeBatch.Match([row with { Path = "B" }], request, "phone").Single());
        Refused(ApiResult.Malformed, () => FolderChangeText.StateName("other", "phone"));

        // The screen gets a sentence; the word of the protocol is the cause that goes to the log.
        static void Refused(string cause, Func<object?> act)
        {
            var error = Assert.Throws<System.IO.InvalidDataException>(act);
            Assert.Equal((global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed), cause), (error.Message, error.InnerException?.Message));
        }
    }

    /// <summary>Only a removal and a copy give a number. One file is "1 file" in every form of the count, and any other number has the plural.</summary>
    [Fact]
    public void Counts_say_one_file_or_several()
    {
        static string Said(long? files, string counts, string outcome) => FolderChangeText.Counts(new("A", FolderStateChange.Synced, FolderStateChange.Synced, false, FolderStateChange.Synced, outcome, files, files == null ? null : 43, counts, [], []));
        foreach (var outcome in new[] { FolderStateOutcome.None, FolderStateOutcome.StopSync, FolderStateOutcome.SyncAgain })
            Assert.Equal(["", ""], new long?[] { 2, null }.Select(files => Said(files, FolderStateOutcome.LastKnown, outcome)));
        foreach (var outcome in new[] { FolderStateOutcome.CopyToPc, FolderStateOutcome.CopyToDropbox })
        {
            Assert.Equal(["Last known: 0 files (43 B)", "Last known: 1 file (43 B)", "Last known: 2 files (43 B)"], new long?[] { 0, 1, 2 }.Select(files => Said(files, FolderStateOutcome.LastKnown, outcome)));
            Assert.Equal("File count and size unknown", Said(null, FolderStateOutcome.NotKnown, outcome));
        }
        Assert.StartsWith("1 file (43 B). ", Said(1, FolderStateOutcome.Current, FolderStateOutcome.RemovePc), StringComparison.Ordinal);
        Assert.StartsWith("2 files (43 B). ", Said(2, FolderStateOutcome.Current, FolderStateOutcome.RemovePc), StringComparison.Ordinal);
        Assert.Equal("Last known: 1 file (43 B). Only matching copies are removed. Ignored files inside can be removed too.", Said(1, FolderStateOutcome.LastKnown, FolderStateOutcome.RemoveDropbox));
        Assert.Equal("Last known: 2 files, 43 B, without ignored files. Ignored files inside can be removed too.", Said(2, FolderStateOutcome.LastKnown, FolderStateOutcome.RemoveDropbox));
        Assert.Equal("Any copy of the folder, including ignored files", Said(null, FolderStateOutcome.NotKnown, FolderStateOutcome.RemoveDropbox));
    }

    [Fact]
    public void Click_uses_the_observed_copy_and_ticks_mixed_parents_but_not_the_root()
    {
        var index = FolderDraft.Index([new Exclusion("Parent/A", Kept.Local)]);
        var draft = new FolderDraft(); draft.Load(index.States, index.Below);
        Assert.False(draft.Broken("Parent/A", false)); Assert.False(draft.Broken("Parent", true));
        Assert.True(draft.Broken("parent/a", true));
        draft.Toggle("local", "", false); Assert.Empty(draft.Staged);
        draft.Toggle("local", "Other", false); Assert.Equal(FolderStateChange.PcOnly, draft.Staged["Other"]);
        draft.Clear();
        Assert.Null(draft.Tick("Parent", "local")); draft.Toggle("local", "Parent", false);
        Assert.Equal(FolderStateChange.Synced, draft.Staged["Parent/A"]);
        draft.Clear(); draft.Toggle("local", "Parent/A", true);
        Assert.Equal(FolderStateChange.DropboxOnly, draft.Staged["Parent/A"]);
    }

    /// <summary>With what was listed, a line in a folder unticked on one side says what the Save does with the item.</summary>
    [Fact]
    public async Task Displayed_state_with_the_listings_is_the_state_the_save_gives()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\P", "/P", "account").Definition;
        var index = FolderDraft.Index([new Exclusion("Stored", Kept.Remote)]);
        var draft = new FolderDraft(); draft.Load(index.States, index.Below);
        draft.Stage("F", FolderStateChange.DropboxOnly); draft.Stage("F/B", FolderStateChange.Synced); draft.Stage("G", FolderStateChange.DropboxOnly);
        var listings = new FolderListings(); const string pc = "local";
        string Shown(string path, bool appeared = false) => draft.Displayed(path, appeared, pair, listings);
        Assert.Equal(FolderStateChange.DropboxOnly, Shown("F/pc")); // Nothing is known of either side yet.
        Task<FolderChild[]> List(string side, string address) => listings.Get(side, address, () => Task.FromResult<FolderChild[]>(
            side == pc ? [new("B", true), new("pc", true), new("both", false)] : [new("B", true), new("both", false)]));
        foreach (var folder in new[] { "F", "G", "Stored" }) foreach (var side in new[] { pc, SetExclusion.Remote })
            await List(side, FolderSelection.Child(side, side == pc ? pair.LocalRoot : pair.RemoteRoot, folder));
        Assert.Equal(FolderStateChange.Synced, Shown("F/pc")); Assert.Equal(FolderStateChange.Synced, Shown("F/pc/deep"));
        Assert.Equal(FolderStateChange.DropboxOnly, Shown("F/both")); Assert.Equal(FolderStateChange.Synced, Shown("F/B/pc"));
        // A folder with one tick goes as a whole, and a stored rule stays what it is.
        Assert.Equal(FolderStateChange.DropboxOnly, Shown("G/pc")); Assert.Equal(FolderStateChange.DropboxOnly, Shown("Stored/pc")); Assert.Equal(FolderStateChange.NotSynced, Shown("Stored", appeared: true));
        // The Save sends what is returned here, and the page shows what is staged.
        var saved = await draft.Rows(pair, List);
        Assert.All(new[] { saved, draft.Staged.AsEnumerable() }, rows =>
            Assert.Equal([("F/both", FolderStateChange.DropboxOnly), ("G", FolderStateChange.DropboxOnly)], rows.Select(row => (row.Key, row.Value)).Order()));
        Assert.Equal(FolderStateChange.Synced, draft.Displayed("F/pc", false));
    }

    [Fact]
    public void Broken_uses_staged_and_inherited_state_only_with_positive_listing_evidence()
    {
        var draft = new FolderDraft();
        draft.Stage("Parent", FolderStateChange.NotSynced);
        Assert.True(draft.Broken("Parent", true)); Assert.True(draft.Broken("Parent/Child", true));
        Assert.False(draft.Broken("Parent/Child", false));
        draft.Stage("Parent/Child", FolderStateChange.Synced);
        Assert.False(draft.Broken("Parent/Child", true));
    }

    /// <summary>The other copy of an unticked folder is expected until its removal has finished, whether it waits or runs; one that stays afterwards is not.</summary>
    [Theory, InlineData(null), InlineData("5")]
    public void Broken_does_not_count_a_copy_that_is_still_to_be_removed(string? started)
    {
        var index = FolderDraft.Index([new Exclusion("Parent/A", Kept.Local)]); var draft = new FolderDraft();
        draft.Load(index.States, index.Below, [new PendingRemoval("Parent/A", global::SyncShark.Core.Contracts.Side.Remote, started)]);
        Assert.False(draft.Broken("parent/a", true));
        draft.Stage("Parent/A", FolderStateChange.NotSynced);
        Assert.True(draft.Broken("Parent/A", true));
        draft.Clear(); draft.Load(index.States, index.Below);
        Assert.True(draft.Broken("Parent/A", true));
    }

    [Fact]
    public void Folder_and_first_sync_words_take_the_clients_own_nouns()
    {
        Assert.Equal("Only on this phone", FolderChangeText.StateName(FolderStateChange.PcOnly, "phone"));
        Assert.Equal("The copy of Photos on this phone goes to Sync Shark's bin. The folder stays in Dropbox.", FolderChangeText.Explanation(FolderStateOutcome.RemovePc, "Trips/Photos", "phone"));
        Assert.Equal("Sync Shark removes the copy of Photos from Dropbox. The folder stays on this phone. For removed copies, check Deleted files on dropbox.com.",
            FolderChangeText.Explanation(FolderStateOutcome.RemoveDropbox, "Trips/Photos", "phone"));
        Assert.Equal("This phone wins", FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins, "phone"));
        Assert.Equal("Files only in Dropbox copy to this phone. Files only on this phone go to Sync Shark’s bin.",
            FirstSyncChoice.Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Match, "phone"));
        // A folder that syncs again ends with the one warning, for every choice; a first sync does not say it.
        const string Warning = "Leave this folder alone until this finishes. Anything you add, change, rename or delete before then can be undone or end up in a bin.";
        const string Added = " " + Warning;
        Assert.Equal("Files only in Dropbox copy to this phone. Files only on this phone go to Sync Shark’s bin." + Added,
            FirstSyncChoice.Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Match, "phone", rejoin: true));
        Assert.Equal("Files only on this phone copy to Dropbox. Files only in Dropbox are removed from Dropbox." + Added,
            FirstSyncChoice.Effect(FirstRunPolicy.LocalWins, FolderStateChange.Match, "phone", rejoin: true));
        Assert.Equal("Files only on this phone copy to Dropbox. Files only in Dropbox are removed from Dropbox.",
            FirstSyncChoice.Effect(FirstRunPolicy.LocalWins, FolderStateChange.Match, "phone"));
        Assert.Equal("The newer version wins. If the times don't tell us which is newer, Dropbox wins. Files copy across unless Sync Shark can verify that the same copy was deleted from Dropbox after it last changed on this phone. In that case the phone copy goes to Sync Shark’s bin.",
            FirstSyncChoice.Effect(FirstRunPolicy.NewestWins, FolderStateChange.Respect, "phone"));
        // A folder that syncs again adds the warning to every choice; a first sync keeps the choice's own sentence.
        Assert.Equal("Files found on only one side are copied to the other, even if they were deleted there." + Added,
            FirstSyncChoice.Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Keep, "phone", rejoin: true));
        Assert.Equal("Files found on only one side are copied to the other, even if they were deleted there.",
            FirstSyncChoice.Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Keep, "phone"));
        foreach (var differs in new[] { FirstRunPolicy.NewestWins, FirstRunPolicy.LocalWins, FirstRunPolicy.DropboxWins })
            foreach (var oneSide in new[] { FolderStateChange.Keep, FolderStateChange.Respect, FolderStateChange.Match }) {
                var first = FirstSyncChoice.Effect(differs, oneSide, "phone");
                var again = FirstSyncChoice.Effect(differs, oneSide, "phone", rejoin: true);
                if (FirstSyncChoice.Refusal(differs, oneSide) is { } refusal) {
                    Assert.Equal(refusal, first);
                    Assert.Equal(refusal, again);
                } else {
                    Assert.DoesNotContain(Warning, first);
                    Assert.EndsWith(" " + Warning, again);
                    Assert.Equal(2, again.Split(Warning).Length);
                }
            }
        // A client that explains each choice by itself gets the same sentences in two parts.
        Assert.Equal(FirstSyncChoice.Effect(FirstRunPolicy.NewestWins, FolderStateChange.Respect, "phone"),
            FirstSyncChoice.WinnerEffect(FirstRunPolicy.NewestWins, "phone") + " " + FirstSyncChoice.Effect(FirstRunPolicy.NewestWins, FolderStateChange.Respect, "phone", newest: false));
        Assert.Equal("This phone’s version wins.", FirstSyncChoice.WinnerEffect(FirstRunPolicy.LocalWins, "phone")); Assert.Null(FirstSyncChoice.WinnerEffect(FirstRunPolicy.DropboxWins, "phone"));
        Assert.Throws<System.IO.InvalidDataException>(() => FolderChangeText.StateName("unknown", "phone"));
    }

    [Fact]
    public void Picker_keeps_only_folders_inside_its_location_in_name_order()
    {
        var location = FolderPicker.Location;
        Assert.Equal("/", location);
        FolderChild[] found = [new("b", true, Folder: "Work"), new("a.txt", false, Folder: "Work"), new("a", true, Folder: "Work"), new("x/y", true)];
        var kept = found.Select(c => (Child: c, Path: FolderPicker.Found(c, location))).Where(r => r.Path != null).ToArray();
        Assert.Equal(["Work/a", "Work/b"], FolderPicker.ResultOrder(kept, r => r.Child.Name, r => r.Path!, StringComparer.Ordinal).Select(r => r.Path));
        Assert.Null(FolderPicker.Found(new("b", true, Folder: "Other"), "/Work"));
        Assert.Equal("/Work/a", FolderPicker.ChosenRoot("Work/a"));
    }

    [Fact]
    public void Account_name_falls_back_to_the_id_for_a_missing_or_email_name()
    {
        Assert.Equal("id1", AccountName.Readable(new("id1", "person@example.com")));
        Assert.Equal("id1", AccountName.Readable(new("id1", " ")));
        Assert.Equal("Team", AccountName.Readable(new("id1", "Team")));
        Assert.Equal("id2", AccountName.Label(new Dictionary<string, string> { ["id1"] = "Team" }, "id2"));
    }

    [Fact]
    public async Task Save_runs_a_root_move_alone_and_stops_at_the_first_failed_edit()
    {
        var ran = new List<string>();
        Func<Task<bool>> Step(string name, bool ok) => () => { ran.Add(name); return Task.FromResult(ok); };
        Assert.True(await PairDraft.Save(false, true, Step("create", true), Step("move", true), Step("folders", true)));
        Assert.Equal(["move"], ran);
        ran.Clear();
        Assert.False(await PairDraft.Save(false, false, Step("create", true), Step("move", true), Step("folders", false), Step("name", true)));
        Assert.Equal(["folders"], ran);
        ran.Clear();
        Assert.True(await PairDraft.Save(true, false, Step("create", true), Step("move", true), Step("folders", false), Step("name", true)));
        Assert.Equal(["create"], ran);
    }

    /// <summary>Checks restoring staged outcomes keeps a synced child under a one-side parent.</summary>
    [Fact]
    public void Restoring_staged_outcomes_keeps_a_synced_child_under_a_one_side_parent()
    {
        var draft = new FolderDraft();
        draft.Stage("Parent", FolderStateChange.DropboxOnly);
        draft.Stage("Parent/Child", FolderStateChange.Synced);
        // Child first: replaying this order through Stage would let the one-side parent drop the child's exception.
        var snapshot = draft.Staged.OrderByDescending(p => p.Key.Length).ToDictionary(p => p.Key, p => p.Value);
        draft.Clear(); draft.Stage("Other", FolderStateChange.NotSynced);
        draft.RestoreStaged(snapshot);
        Assert.Equal(snapshot.OrderBy(p => p.Key), draft.Staged.OrderBy(p => p.Key));
        Assert.Equal(FolderStateChange.Synced, draft.Outcome("Parent/Child"));
        Assert.Equal(FolderStateChange.DropboxOnly, draft.Outcome("Parent"));
    }

    [Fact]
    public void Draft_outcome_matches_the_changes_queued_for_save()
    {
        var index = FolderDraft.Index([new Exclusion("Parent", Kept.Local), new Exclusion("Parent/Stored", Kept.Both)]);
        var draft = new FolderDraft(); draft.Load(index.States, index.Below);
        draft.Stage("Parent", FolderStateChange.DropboxOnly);
        Assert.Equal(FolderStateChange.DropboxOnly, draft.Outcome("Parent"));
        Assert.Equal(draft.Staged["Parent"], draft.Outcome("Parent/Child"));
        Assert.Equal(FolderStateChange.DropboxOnly, draft.Outcome("Parent/Stored")); // The Save replaces the rule inside.
        foreach (var path in new[] { "Parent", "Parent/Child", "Parent/Stored" }) draft.Stage(path, draft.Outcome(path));
        Assert.Equal(FolderStateChange.DropboxOnly, Assert.Single(draft.Staged).Value);
    }

    [Fact]
    public void Draft_indexes_stored_rules_and_stages_one_side_states()
    {
        var index = FolderDraft.Index([new Exclusion("Photos", Kept.Local), new Exclusion("Photos", Kept.Remote)]);
        Assert.Equal(["Photos"], index.Paths); Assert.Equal(1, index.Below[""].Sum());
        var stored = new FolderDraft(); stored.Load(index.States, index.Below);
        Assert.Equal(FolderStateChange.PcOnly, stored.CurrentState("Photos/Sub")); Assert.Equal(FolderStateChange.Synced, stored.CurrentState("Music"));
        var draft = new FolderDraft();
        draft.SetIncluded("local", "Music", false);
        Assert.Equal(FolderStateChange.PcOnly, draft.Staged["Music"]);
        Assert.False(draft.Tick("Music", "local")); Assert.True(draft.Tick("Music", "remote"));
        draft.Stage("Music", FolderStateChange.Synced);
        Assert.Empty(draft.Staged);
    }
}
