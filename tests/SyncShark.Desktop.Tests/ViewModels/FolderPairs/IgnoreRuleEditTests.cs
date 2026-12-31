using TextKey = SyncShark.Core.Contracts.TextKey;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Editing a pair's ignore rules and saving them.</summary>
public sealed class IgnoreRuleEditTests
{
    /// <summary>Checks that Save sends both snapshots and Discard sends no request.</summary>
    [Fact]
    public async Task Save_sends_opened_and_requested_lists_together_and_discard_sends_nothing()
    {
        var (pair, host, vm) = SelectionPage();
        vm.Draft=IgnoreRule.Parse("FileName:keep"); await vm.Discard.ExecuteAsync(); Assert.Empty(host.Updates);
        vm.Draft=IgnoreRule.Parse("FileName:keep"); await vm.Save.ExecuteAsync();
        vm.Draft=[]; await vm.Save.ExecuteAsync();
        Assert.Collection(host.Updates,
            add=>{ Assert.Empty(add.OriginalIgnores!); Assert.Equal("keep",Assert.Single(add.Ignores!).Value); },
            remove=>{ Assert.Equal("keep",Assert.Single(remove.OriginalIgnores!).Value); Assert.Empty(remove.Ignores!); });
        Assert.All(host.Updates,u=>{ Assert.Null(u.IgnoreRuleDelta); Assert.Equal(pair.Id,u.Id); });
    }

    /// <summary>The reserved folder has a row of its own, with and without other rules; it cannot be removed and is never sent.</summary>
    [Fact]
    public async Task The_reserved_folder_is_shown_and_cannot_be_removed_or_saved()
    {
        var (_, host, vm) = SelectionPage();
        foreach (var draft in new[] { "", "FileName:keep" }.Select(IgnoreRule.Parse))
        {
            vm.Draft = draft;
            Assert.Equal(draft.Count, vm.IgnoreRows.Count());
            var row = vm.ReservedRow;
            Assert.Equal(("Sync Shark Activity", "Holds your devices' history. Never synced."), (row.Title, row.Subtitle));
            Assert.Equal(ClientText.Get(ClientKey.Remove), row.PrimaryLabel);
            Assert.False(row.PrimaryCommand.CanExecute(null));
            await row.PrimaryCommand.ExecuteAsync();
            Assert.Equal(draft, vm.Draft);
        }
        await vm.Save.ExecuteAsync();
        Assert.Equal("keep", Assert.Single(Assert.Single(host.Updates).Ignores!).Value);
    }

    // One pair with the given rules of its own; Settings holds a file name and two folder names.
    private static (ReleasedCommandHost Host, PairsViewModel Page, RecordingDialogService Dialogs) Inheriting(params IgnoreRule[] own)
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account");
        var host = new ReleasedCommandHost([pair with { Definition = pair.Definition with { Rules = pair.Definition.Rules with { Ignores = own } } }]);
        var dialogs = new RecordingDialogService();
        var page = Page(host, dialogs);
        page.Inherited = [new(IgnoreRule.KindName.FileName, "thumbs.db"), new(IgnoreRule.KindName.FolderName, "cache"), new(IgnoreRule.KindName.FolderName, "node_modules")];
        return (host, page, dialogs);
    }

    private static string[] Lines(PairsViewModel page) => page.InheritedRows.Select(row => row.Key + ": " + row.Value).ToArray();

    /// <summary>A new pair has no rule of its own and shows those it inherits, by kind.</summary>
    [Fact]
    public async Task A_new_pair_shows_only_inherited_rules()
    {
        var (_, page, _) = Inheriting();
        await page.Add.ExecuteAsync();
        Assert.Empty(page.Selected!.Definition.Id);
        Assert.Empty(page.IgnoreRows);
        Assert.Equal(["File name: thumbs.db", "Folder name: cache, node_modules"], Lines(page));
        page.Inherited = [];
        Assert.Empty(page.InheritedRows);
        Assert.Equal("No ignore rules", page.InheritedEmpty);
    }

    /// <summary>A rule in both lists stands once, in the pair's own; removing that copy asks nothing and the rule stays listed as inherited.</summary>
    [Fact]
    public async Task Removing_the_pairs_copy_of_an_inherited_rule_asks_nothing()
    {
        var (host, page, dialogs) = Inheriting(new IgnoreRule(IgnoreRule.KindName.FolderName, "Node_Modules"));
        var row = Assert.Single(page.IgnoreRows);
        Assert.Equal(("Folder name, Also in Settings", "Remove from This Pair Only"), (row.Subtitle, row.PrimaryLabel));
        Assert.Equal(["File name: thumbs.db", "Folder name: cache"], Lines(page));
        await row.PrimaryCommand.ExecuteAsync();
        Assert.Equal(["File name: thumbs.db", "Folder name: cache, node_modules"], Lines(page));
        await page.Save.ExecuteAsync();
        Assert.Empty(dialogs.Confirmations);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
    }

    /// <summary>A removed rule that nothing else covers is asked about once, before the name or a rule is sent; Cancel keeps every edit.</summary>
    [Fact]
    public async Task Removing_a_rule_that_stops_applying_asks_once_before_the_first_step()
    {
        var (host, page, dialogs) = Inheriting(new(IgnoreRule.KindName.FileExtension, ".bak"), new(IgnoreRule.KindName.FileName, "old"), new(IgnoreRule.KindName.FolderName, "cache"));
        page.Draft = IgnoreRule.Parse("FileName:old");
        page.NameDraft = "Pair B";
        dialogs.ConfirmResult = false;
        var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(sends, host.Sends);
        Assert.Equal(IgnoreRule.Parse("FileName:old"), page.Draft);
        Assert.Equal("Pair B", page.NameDraft);
        var asked = Assert.Single(dialogs.Confirmations);
        Assert.Equal(("Remove This Ignore Rule?", "Save Changes", "Cancel", true), (asked.Title, asked.ConfirmText, asked.CancelText, asked.IsDestructive));
        Assert.Equal(string.Join(Environment.NewLine, "Pair A", "File extension: .bak", "",
            "Files no longer ignored will sync again in this pair. Edits made meanwhile will sync too, and deletions will remove unchanged copies on the other side."), asked.Message);
        page.Draft = [];
        dialogs.ConfirmResult = true;
        await page.Save.ExecuteAsync();
        Assert.Equal(2, dialogs.Confirmations.Count);
        Assert.Equal("Remove These Ignore Rules?", dialogs.Confirmations[1].Title);
        Assert.Contains("File name: old", dialogs.Confirmations[1].Message);
        Assert.DoesNotContain("cache", dialogs.Confirmations[1].Message);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        Assert.Equal("Pair B", host.Pairs.Single().Definition.Name);
    }

    /// <summary>The inherited rules follow Settings while a draft is open, and the draft stays.</summary>
    [Fact]
    public void Inherited_rules_change_while_a_draft_is_open()
    {
        var (_, page, _) = Inheriting();
        page.Draft = IgnoreRule.Parse("FolderName:cache");
        Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "typed"));
        var raised = new List<string?>();
        page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        page.Inherited = [new(IgnoreRule.KindName.FolderName, "cache")];
        Assert.Contains(nameof(page.InheritedRows), raised);
        Assert.Contains(nameof(page.IgnoreRows), raised);
        Assert.Empty(page.InheritedRows);
        Assert.Equal("All listed above", page.InheritedEmpty);
        page.Inherited = [new(IgnoreRule.KindName.FileName, "new")];
        Assert.Equal(["File name: new"], Lines(page));
        Assert.Equal("Folder name", Assert.Single(page.IgnoreRows).Subtitle);
        Assert.Equal(IgnoreRule.Parse("FolderName:cache"), page.Draft);
        Assert.Equal((IgnoreRule.KindName.FileName, "typed"), (page.RuleKind, page.RuleInput));
    }

    /// <summary>Checks direct and staged input against a concurrent edit and the returned draft.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Typed_rules_are_prepared_once_and_the_reply_becomes_the_next_draft(bool stage)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService()); Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "J\u030C"));
        if(stage) { await page.AddRule.ExecuteAsync(); Assert.Equal(IgnoreRule.Parse("FileName:J\u030C"),page.Draft); }
        await host.Call("pair.update",new PairUpdate("p",Ignores:[new(IgnoreRule.KindName.FolderName,"cache")]));
        var sends=host.Sends;
        await page.Save.ExecuteAsync(); Assert.Equal(IgnoreRule.Parse("FileName:j\u030C;FolderName:cache"),page.Draft); Assert.Empty(page.RuleInput);
        await page.Save.ExecuteAsync(); Assert.Equal(sends+1,host.Sends);
        await page.IgnoreRows.First().PrimaryCommand.ExecuteAsync(); await page.Save.ExecuteAsync();
        Assert.Equal("cache",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
    }

    /// <summary>Rejects invalid drafts without committing a valid prefix.</summary>
    [Fact]
    public async Task Invalid_edits_stay_editable_and_cannot_partially_save()
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService {DraftAnswer=Massdex.SyncShark.Desktop.Services.DraftChoice.Save});
        page.Draft=IgnoreRule.Parse("FileName:a"); await page.Save.ExecuteAsync();
        page.Draft=IgnoreRule.Parse("FileName:b"); page.RuleInput="not:a name"; var sends=host.Sends;
        Assert.False(await page.ResolveDraft()); Assert.Equal(sends,host.Sends); Assert.Equal("not:a name",page.RuleInput);
        Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "bad/path"));
        Assert.False(await page.ResolveDraft()); Assert.Equal("bad/path",page.RuleInput);
        Assert.Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),page.ErrorMessage);
        Assert.Equal("a",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
        Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "c")); Assert.True(await page.ResolveDraft()); Assert.Equal(IgnoreRule.Parse("FileName:b;FileName:c"),page.Draft);
    }

    /// <summary>Keeps the original draft baseline when the reply is lost or an edit supersedes it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Lost_or_superseded_reply_cannot_advance_only_the_baseline(bool lost)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService {DraftAnswer=Massdex.SyncShark.Desktop.Services.DraftChoice.Save});
        page.Draft=IgnoreRule.Parse("FileName:a;FileName:b"); await page.Save.ExecuteAsync();
        await host.Call("pair.update",new PairUpdate("p",IgnoreRuleDelta:new(new(IgnoreRule.KindName.FileName,"c"),true)));
        page.Draft=IgnoreRule.Parse("FileName:d"); Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "e"));
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.HoldReplies=held.Task; host.LoseNextReply=lost; var sends=host.Sends;
        var pending=page.ResolveDraft();
        if(!lost) Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "f"));
        held.SetResult(); Assert.False(await pending); Assert.Equal(sends+1,host.Sends);
        Assert.Equal(IgnoreRule.Parse("FileName:d"),page.Draft); Assert.Equal(lost?"e":"f",page.RuleInput);
        Assert.Equal(["c","d","e"],host.Pairs.Single().Definition.Rules.Ignores.Select(x=>x.Value));
        Assert.True(await page.ResolveDraft()); Assert.Contains(new IgnoreRule(IgnoreRule.KindName.FileName,"c"),page.Draft);
    }
}
