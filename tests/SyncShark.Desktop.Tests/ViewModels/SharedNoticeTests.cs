using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shared Notices rules as another client (a phone) uses them.</summary>
public sealed class SharedNoticeTests
{
    private static readonly string[] Words = [NoticeOffer.Rename, NoticeOffer.Swap, NoticeOffer.Ignore];

    [Fact]
    public void Row_offers_follow_visibility_and_the_set_offers_only_what_every_summary_allows()
    {
        var item = new ItemInfo("a", nameof(TextKey.FailNameForbidden), Actions: [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.Mute, NoticeOffer.Restore, NoticeOffer.DeleteRefusedVersion]);
        Assert.True(NoticeOffer.Row(item, false, NoticeOffer.Ignore));
        Assert.True(NoticeOffer.Row(item, false, NoticeOffer.Mute));
        Assert.False(NoticeOffer.Row(item, true, NoticeOffer.Mute));
        Assert.False(NoticeOffer.Row(item with { Path="" }, false, NoticeOffer.Mute));
        Assert.Equal("Always ignored (1)",NoticeFilter.ReasonLabel(new(null,nameof(TextKey.MutedItem),"Always ignored",Count:1),"phone"));
        Assert.False(NoticeOffer.Row(item, true, NoticeOffer.Ignore));
        Assert.True(NoticeOffer.Row(item, true, NoticeOffer.Restore));
        Assert.False(NoticeOffer.Row(item, false, NoticeOffer.Restore));
        Assert.True(NoticeOffer.Row(item, true, NoticeOffer.Retry));
        Assert.False(NoticeOffer.Row(item, false, NoticeOffer.DeleteRefusedVersion));
        Assert.True(NoticeOffer.Row(item with { Version = "v1" }, false, NoticeOffer.DeleteRefusedVersion));
        Assert.False(NoticeOffer.Row(item with { Path = null }, false, NoticeOffer.Retry));
        ItemInfo[] scope = [new(null, "x", Actions: Words, Count: 2), new(null, "y", Actions: [NoticeOffer.Ignore], Count: 3)];
        Assert.True(NoticeOffer.Set(scope, NoticeOffer.Ignore));
        Assert.False(NoticeOffer.Set(scope, NoticeOffer.Rename));
        Assert.False(NoticeOffer.Set([], NoticeOffer.Ignore));
        Assert.False(NoticeOffer.OneSet(scope, NoticeOffer.Ignore));
        Assert.Equal(5, NoticeOffer.Count(scope));
    }

    /// <summary>Every word a host can list for a notice has its row in the one table of actions, and the Windows list takes each from there.</summary>
    [Fact]
    public void Every_action_word_has_a_row_in_the_shared_table()
    {
        static T[] Fields<T>(Type owner) => [.. owner.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Select(field => field.GetValue(null)).OfType<T>()];
        var table = Fields<NoticeAction>(typeof(NoticeAction));
        Assert.Equal(Fields<string>(typeof(NoticeOffer)).Order(StringComparer.Ordinal), table.Select(action => action.Word).Distinct().Order(StringComparer.Ordinal));
        Assert.All(table, action => Assert.Equal(action.State == null, action.Effect == null));
        Assert.Equal(table.Except([NoticeAction.MuteFolder]).OrderBy(action => action.Word, StringComparer.Ordinal),
            Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeActionDisplay.All.Select(shown => shown.Action).OrderBy(action => action.Word, StringComparer.Ordinal));
    }

    [Fact]
    public void A_chosen_reason_and_character_stay_at_zero_and_set_requests_carry_the_search()
    {
        var filter = new NoticeFilter();
        filter.ChooseReason(nameof(TextKey.FailNameForbidden));
        filter.Show([], [new(null, ":", Count: 1)]);
        Assert.True(filter.ReadsCharacters);
        Assert.Empty(filter.Characters);
        var kept = Assert.Single(filter.Scope);
        Assert.Equal(0, kept.Count);
        Assert.False(NoticeOffer.Set(filter.Scope, NoticeOffer.Rename));
        Assert.Equal("Invalid name (0)", NoticeFilter.ReasonLabel(kept, "phone"));
        filter.Show([new(null, nameof(TextKey.FailNameForbidden), Actions: Words, Count: 4)], [new(null, ":", Count: 3), new(null, "?", Count: 1)]);
        filter.ChoosePart("?");
        Assert.Equal(ItemList.ByCharacter, filter.GroupBy);
        var rename = filter.SetRename("p", Assert.Single(filter.Scope), swap: true, "doc");
        Assert.Equal(("?", "?", "doc", ItemList.ByCharacter), (rename.Part, rename.Group, rename.Search, rename.GroupBy));
        Assert.Equal(nameof(TextKey.FailNameForbidden), filter.Notice(filter.Scope[0]));
        filter.ChooseReason(null);
        var page = filter.SetPage("p", true, new(null, "r"), "doc");
        Assert.Equal((ItemList.Ignored, ItemList.ByReason, "r", "doc"), (page.View, page.GroupBy, page.Group, page.Search));
    }

    /// <summary>A page ends inside or between pairs and the next one goes on there; every page counts the whole filter, with a pair's own notice apart.</summary>
    [Fact]
    public async Task A_page_over_several_pairs_continues_at_its_pair_and_counts_every_pair()
    {
        const string own = nameof(TextKey.FailRootChanged), busy = nameof(TextKey.FailLocalInUse);
        var a = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        PairInfo[] pairs = [a with { Definition = a.Definition with { LastError = own + "\tdetail" } }, TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account")];
        var sent = new List<ItemList>();
        ApiResult? refusal = null; var refusedPair = "b";
        Task<ApiResult> Call(ItemList query, CancellationToken ct)
        {
            sent.Add(query);
            if (refusal != null && query.Pair == refusedPair) return Task.FromResult(refusal);
            Page<ItemInfo> page = (query.Pair, query.GroupBy, query.After) switch {
                ("a", ItemList.ByReason, _) => new([new(null, own, Actions: [NoticeOffer.Ignore], Count: 3)], null),
                ("b", ItemList.ByReason, null) => new([new(null, busy, Count: 1)], "rest"),
                ("b", ItemList.ByReason, _) => new([new(null, own, Actions: [NoticeOffer.Ignore], Count: 1)], null),
                ("a", _, _) => new([new("a1"), new("a2")], null),
                (_, _, null) => new([new("b1")], "more"),
                _ => new([new("b2")], null) };
            return Task.FromResult(new ApiResult(ApiResult.Ok, page));
        }
        var read = ((string, string?)? start, int size = 2) => NoticePages.Read(Call, pairs, new NoticeFilter().Page("", false, null, null), false, false, start, size, default);

        var first = await read(null);
        Assert.Equal(["a1", "a2"], first.Rows.Select(row => row.Item.Path));
        Assert.Equal("b", first.Next?.Pair);
        Assert.Null(first.Next?.Key);
        Assert.Equal([("a", own, 2L, true), ("a", own, 1L, false), ("b", busy, 1L, false), ("b", own, 1L, true)],
            first.Reasons.Select(row => (row.Owner.Definition.Id, row.Item.Code!, row.Item.Count!.Value, row.Item.Actions != null)));
        var second = await read(first.Next);
        Assert.Equal(["b1"], second.Rows.Select(row => row.Item.Path));
        Assert.Equal(("b", "more"), (second.Next?.Pair, second.Next?.Key));
        sent.Clear();
        var last = await read(second.Next);
        Assert.Equal(("b", "b2"), (Assert.Single(last.Rows).Owner.Definition.Id, last.Rows[0].Item.Path));
        Assert.Null(last.Next);
        Assert.Equal(4, last.Reasons.Count);
        Assert.Equal(("b", "more"), (sent[^1].Pair, sent[^1].After)); // The cursor goes only to the pair it belongs to.
        Assert.Single(sent, query => query.GroupBy == null);
        sent.Clear();
        await read(("a", "a0"), 3);
        Assert.Equal([("a", "a0"), ("b", null)], sent.Where(query => query.GroupBy == null).Select(query => (query.Pair, query.After)));
        refusal = new(ApiResult.Failed);
        var refused = await read(null);
        Assert.Same(refusal, refused.Failed);
        Assert.Null(refused.Next);
        // The pair that can be read keeps its rows, wherever the other one stands and also when the page starts there.
        Assert.Equal(["a1", "a2"], refused.Rows.Select(row => row.Item.Path));
        refusedPair = "a";
        foreach (var start in new (string, string?)?[] { null, ("a", "a0") })
        {
            refused = await read(start);
            Assert.Same(refusal, refused.Failed);
            Assert.Equal(["b1"], refused.Rows.Select(row => row.Item.Path));
            Assert.Equal(("b", "more"), (refused.Next?.Pair, refused.Next?.Key));
            Assert.All(refused.Reasons, row => Assert.Equal("b", row.Owner.Definition.Id));
        }
    }

    [Fact]
    public void Previews_and_results_take_the_clients_own_device_word()
    {
        FolderStateOutcome Row(string path, string outcome) => new(path, "", "", false, FolderStateChange.DropboxOnly, outcome, null, null, FolderStateOutcome.NotKnown, [], []);
        FolderStateOutcome[] items = [Row("a", FolderStateOutcome.None), Row("b", NoticeActionResult.OnPc), Row("c", NoticeActionResult.Changed)];
        Assert.Equal(string.Join(Environment.NewLine, "1: Keep only in Dropbox. Don't copy to this phone.", "1: This item is also on this phone. Change its sync setting in the pair's Dropbox folder list.",
            "1: Changed since the preview. Nothing was done."), NoticePreview.Lines(items, "NoticeKeptDropboxOnly", "phone"));
        var admitted = NoticePreview.Admitted(items, "phone");
        var confirm = FolderChangeBatch.Batch("p", admitted.Select(o => (o.Path, FolderStateChange.DropboxOnly, (string?)null, (string?)null)), "r", FolderChangeBatch.Outcomes(admitted));
        Assert.Equal(("a", "r", FolderStateOutcome.None, false), (Assert.Single(confirm.Rows).Path, confirm.Rows[0].Notice, confirm.Rows[0].Outcome, confirm.Preview));
        var failed = new NoticeActionResult(new Dictionary<string, long> { [NoticeActionResult.Done] = 1, [NoticeActionResult.OnPc] = 1 }, NoticeActionResult.OnPc);
        Assert.Equal("Incomplete or unconfirmed: 1 of 2. This item is also on this phone. Change its sync setting in the pair's Dropbox folder list.", NoticePreview.Result(failed, rename: false, "phone"));
        Assert.True(NoticePreview.TooLarge(new ApiResult(ApiResult.Ok), new Page<RenameLine>([], "next")));
    }

    [Fact]
    public void Notice_labels_activity_and_rename_words_take_the_clients_device_and_bin_words()
    {
        Assert.Equal("Moving to Bin Failed (2)", NoticeFilter.ReasonLabel(new(null, nameof(TextKey.RecycleFailed), Count: 2), "phone"));
        Assert.Equal("Sync Again…", ClientText.Get(NoticeAction.SyncAgain.Label));
        Assert.Equal("Deletion synced to phone (in bin)", RunEventText.ActionText(new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "DeleteLocal", "a", "", "Local"), "phone", "bin"));
        Assert.Equal("Checking for changes on this phone was interrupted", RunEventText.ActionText(new(global::SyncShark.Cli.Shared.RunEventKind.Wait, "Apply", "", "", "Transient"), "phone", "bin"));
        Assert.EndsWith("then copies it to this phone. Other devices see the new name.", RenameCheck.Explanation([new RenameLine("a:", "r", "a_")], "phone"));
    }

    [Fact]
    public void Rename_previews_send_edited_lines_and_confirm_only_admitted_ones()
    {
        var asked = new ItemRename("p", [], true, ItemList.ByReason, "r", Search: "doc");
        Assert.Equal((ItemList.ByReason, (string?)"x"), (RenameCheck.Preview(asked, [], swap: true, "x").GroupBy, RenameCheck.Preview(asked, [], swap: true, "x").Replacement));
        var line = new RenameLine("a:", "r", "a:", NewName: "a_", Outcome: NoticeActionResult.Word(RenameOutcome.Clash));
        var again = RenameCheck.Preview(asked, [line], swap: false, "x");
        Assert.Equal((null, null, null, null), (again.GroupBy, again.Group, again.Search, again.Replacement));
        Assert.Null(Assert.Single(again.Rows).Outcome);
        Assert.True(RenameCheck.Clash(line));
        Assert.False(RenameCheck.Admitted(line, "a_"));
        Assert.Equal("A name cannot contain a slash.", RenameCheck.Status(line with { Outcome = null }, "a/b"));
        Assert.Empty(RenameCheck.Shown(new([line with { Target = null }], null)));
        Assert.Equal("Replace “:” with:", RenameCheck.SwapLabel(true, ":"));
        Assert.Null(RenameCheck.Confirm("p", [line]).Rows[0].Outcome);
    }
}
