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
        Assert.Equal("Always ignored (1)",NoticeFilter.ReasonLabel(new(null,nameof(TextKey.MutedItem),"Always ignored",Count:1),"phone","bin"));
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
        Assert.Equal("Invalid name (0)", NoticeFilter.ReasonLabel(kept, "phone", "bin"));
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

    [Fact]
    public void Previews_and_results_take_the_clients_own_device_word()
    {
        FolderStateOutcome Row(string path, string outcome) => new(path, "", "", false, FolderStateChange.DropboxOnly, outcome, null, null, FolderStateOutcome.NotKnown, [], []);
        FolderStateOutcome[] items = [Row("a", FolderStateOutcome.None), Row("b", NoticeActionResult.OnPc), Row("c", NoticeActionResult.Changed)];
        Assert.Equal(string.Join(Environment.NewLine, "1 items: Kept in Dropbox only, not copied to this phone", "1 items: This item is also on this phone. Change it in the Dropbox tree.",
            "1 items: Changed since the preview. Nothing was done."), NoticePreview.Lines(items, "NoticeKeptDropboxOnly", "phone"));
        var admitted = NoticePreview.Admitted(items, "phone");
        var confirm = FolderChangeBatch.Batch("p", admitted.Select(o => (o.Path, FolderStateChange.DropboxOnly, (string?)null, (string?)null)), "r", FolderChangeBatch.Outcomes(admitted));
        Assert.Equal(("a", "r", FolderStateOutcome.None, false), (Assert.Single(confirm.Rows).Path, confirm.Rows[0].Notice, confirm.Rows[0].Outcome, confirm.Preview));
        var failed = new NoticeActionResult(new Dictionary<string, long> { [NoticeActionResult.Done] = 1, [NoticeActionResult.OnPc] = 1 }, NoticeActionResult.OnPc);
        Assert.Equal("1 of 2 actions failed. This item is also on this phone. Change it in the Dropbox tree.", NoticePreview.Result(failed, rename: false, "phone"));
        Assert.True(NoticePreview.TooLarge(new ApiResult(ApiResult.Ok), new Page<RenameLine>([], "next")));
    }

    [Fact]
    public void Notice_labels_activity_and_rename_words_take_the_clients_device_and_bin_words()
    {
        Assert.Equal("bin failed (2)", NoticeFilter.ReasonLabel(new(null, nameof(TextKey.RecycleFailed), Count: 2), "phone", "bin"));
        Assert.Equal("Deletion synced to phone (in bin)", RunEventText.ActionText(new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "DeleteLocal", "a", "", "Local"), "phone", "bin"));
        Assert.Equal("Retrying phone change scan", RunEventText.ActionText(new(global::SyncShark.Cli.Shared.RunEventKind.Wait, "Apply", "", "", "Transient"), "phone", "bin"));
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
