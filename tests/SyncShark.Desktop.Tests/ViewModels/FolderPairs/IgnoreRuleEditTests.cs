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
        vm.Draft="FileName:keep"; await vm.Discard.ExecuteAsync(); Assert.Empty(host.Updates);
        vm.Draft="FileName:keep"; await vm.Save.ExecuteAsync();
        vm.Draft=""; await vm.Save.ExecuteAsync();
        Assert.Collection(host.Updates,
            add=>{ Assert.Empty(add.OriginalIgnores!); Assert.Equal("keep",Assert.Single(add.Ignores!).Value); },
            remove=>{ Assert.Equal("keep",Assert.Single(remove.OriginalIgnores!).Value); Assert.Empty(remove.Ignores!); });
        Assert.All(host.Updates,u=>{ Assert.Null(u.IgnoreRuleDelta); Assert.Equal(pair.Id,u.Id); });
    }

    /// <summary>The reserved folder stands last in the list, with and without other rules; it cannot be removed and is never sent.</summary>
    [Fact]
    public async Task The_reserved_folder_is_listed_last_and_cannot_be_removed_or_saved()
    {
        var (_, host, vm) = SelectionPage();
        foreach(var draft in new[]{"","FileName:keep"}) {
            vm.Draft=draft; var row=vm.IgnoreRows.Last(); Assert.Equal(draft.Length==0 ? 1 : 2,vm.IgnoreRows.Count());
            Assert.Equal(("Sync Shark Activity","Holds your devices' history. Never synced."),(row.Title,row.Subtitle));
            Assert.Equal(ClientText.Get(ClientKey.Remove),row.PrimaryLabel); Assert.False(row.PrimaryCommand.CanExecute(null));
            await row.PrimaryCommand.ExecuteAsync(); Assert.Equal(draft,vm.Draft);
        }
        await vm.Save.ExecuteAsync(); Assert.Equal("keep",Assert.Single(Assert.Single(host.Updates).Ignores!).Value);
    }

    /// <summary>Checks direct and staged input against a concurrent edit and the returned draft.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Typed_rules_are_prepared_once_and_the_reply_becomes_the_next_draft(bool stage)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService()); page.RuleInput="FileName:J\u030C";
        if(stage) { await page.AddRule.ExecuteAsync(); Assert.Equal("FileName:J\u030C",page.Draft); }
        await host.Call("pair.update",new PairUpdate("p",Ignores:[new(IgnoreRule.KindName.FolderName,"cache")]));
        var sends=host.Sends;
        await page.Save.ExecuteAsync(); Assert.Equal("FileName:j\u030C;FolderName:cache",page.Draft); Assert.Empty(page.RuleInput);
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
        page.Draft="FileName:a"; await page.Save.ExecuteAsync();
        page.Draft="FileName:b"; page.RuleInput="not a rule"; var sends=host.Sends;
        Assert.False(await page.ResolveDraft()); Assert.Equal(sends,host.Sends); Assert.Equal("not a rule",page.RuleInput);
        page.RuleInput="FileName:bad/path";
        Assert.False(await page.ResolveDraft()); Assert.Equal("FileName:bad/path",page.RuleInput);
        Assert.Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),page.ErrorMessage);
        Assert.Equal("a",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
        page.RuleInput="FileName:c"; Assert.True(await page.ResolveDraft()); Assert.Equal("FileName:b;FileName:c",page.Draft);
    }

    /// <summary>Keeps the original draft baseline when the reply is lost or an edit supersedes it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Lost_or_superseded_reply_cannot_advance_only_the_baseline(bool lost)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService {DraftAnswer=Massdex.SyncShark.Desktop.Services.DraftChoice.Save});
        page.Draft="FileName:a;FileName:b"; await page.Save.ExecuteAsync();
        await host.Call("pair.update",new PairUpdate("p",IgnoreRuleDelta:new(new(IgnoreRule.KindName.FileName,"c"),true)));
        page.Draft="FileName:d"; page.RuleInput="FileName:e";
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.HoldReplies=held.Task; host.LoseNextReply=lost; var sends=host.Sends;
        var pending=page.ResolveDraft();
        if(!lost) page.RuleInput="FileName:f";
        held.SetResult(); Assert.False(await pending); Assert.Equal(sends+1,host.Sends);
        Assert.Equal("FileName:d",page.Draft); Assert.Equal(lost?"FileName:e":"FileName:f",page.RuleInput);
        Assert.Equal(["c","d","e"],host.Pairs.Single().Definition.Rules.Ignores.Select(x=>x.Value));
        Assert.True(await page.ResolveDraft()); Assert.Contains("FileName:c",page.Draft);
    }
}
