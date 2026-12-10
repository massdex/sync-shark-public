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
            Assert.Equal(ApiResult.Stale, Assert.Throws<System.IO.InvalidDataException>(() => FolderChangeBatch.Match([stale], request, "phone").Single()).Message);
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

    [Fact]
    public void Folder_and_first_sync_words_take_the_clients_own_nouns()
    {
        Assert.Equal("Only on this phone", FolderChangeText.StateName(FolderStateChange.PcOnly, "phone"));
        Assert.Equal("Keep in Dropbox and move the phone copy to the bin, including ignored files inside.", FolderChangeText.Explanation(FolderStateOutcome.RemovePc, "phone", "bin"));
        Assert.Equal("This phone wins", FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins, "phone"));
        Assert.Equal("For items with no sync record, move phone-only items to the bin and copy Dropbox-only items to this phone.",
            FirstSyncChoice.Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Match, "phone", "bin"));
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
        Assert.Equal(FolderStateChange.NotSynced, draft.Outcome("Parent/Stored"));
        foreach (var path in new[] { "Parent", "Parent/Child", "Parent/Stored" }) draft.Stage(path, draft.Outcome(path));
        Assert.Equal(FolderStateChange.DropboxOnly, Assert.Single(draft.Staged).Value);
    }

    [Fact]
    public void Draft_indexes_stored_rules_and_stages_one_side_states()
    {
        var index = FolderDraft.Index([new Exclusion("Photos", Kept.Local), new Exclusion("Photos", Kept.Remote)]);
        Assert.Equal(["Photos"], index.Paths); Assert.Equal(1, index.Below[""]);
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
