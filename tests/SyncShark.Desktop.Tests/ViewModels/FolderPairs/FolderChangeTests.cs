using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

public sealed class FolderChangeTests
{
    /// <summary>Only a definition change should invalidate the cached folder rules and listings.</summary>
    [Fact]
    public async Task Activity_updates_the_card_without_reloading_folder_rules_or_listings() {
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account");
        a=a with {Definition=a.Definition with {Rules=a.Definition.Rules with {Exclusions=[new("Child")]}}};
        var host=new StatusPairsHost(new([a])); host.Set(a); int listings=0; host.Sent=o=>{if(o is FolderChildren) listings++;};
        var external=new RecordingExternalActions(); var page=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await page.LoadExclusions(); await page.Listing("local",a.Definition.LocalRoot); var prior=listings; Assert.NotEqual(0,prior);
        var updates=new List<string?>(); page.PropertyChanged+=(_,e)=>updates.Add(e.PropertyName);
        var activity=new global::SyncShark.Core.Contracts.PairActivityInfo(global::SyncShark.Core.Contracts.PairActivityKind.Compare);
        host.Set(a with {Activity=activity}); page.Refresh(); Assert.False(page.Tick(a.Definition,"Child","local"));
        Assert.DoesNotContain(nameof(page.LoadingExclusions),updates); Assert.DoesNotContain(nameof(page.ExcludedPaths),updates);
        Assert.Equal(activity,Assert.Single(page.Pairs).Facts.Activity);
        await page.Listing("local",a.Definition.LocalRoot); Assert.Equal(prior,listings);
        a=a with {Definition=a.Definition with {Name="Updated"}}; host.Set(a); page.Refresh(); await page.LoadExclusions();
        Assert.Equal("Updated",page.Selected!.Definition.Name); Assert.Contains(nameof(page.ExcludedPaths),updates); updates.Clear();
        a=a with {Definition=a.Definition with {Rules=a.Definition.Rules with {Exclusions=[new("Other")]}}};
        host.Set(a); page.Refresh(); await page.LoadExclusions(); Assert.Contains(nameof(page.LoadingExclusions),updates);
        Assert.Equal("Other",Assert.Single(page.ExcludedPaths).Title); Assert.True(page.Tick(a.Definition,"Child","local")); Assert.False(page.Tick(a.Definition,"Other","local"));
    }
    public static IEnumerable<object[]> ReachableTicks() {
        foreach(var start in new[]{Synced,Both,Pc,Dropbox}) foreach(var pc in new[]{false,true}) foreach(var db in new[]{false,true}) {
            var target=pc ? db ? Synced : Dropbox : db ? Pc : Both;
            if(!(start==Pc && target==Dropbox || start==Dropbox && target==Pc)) yield return [start.Value,pc,db,target.Value];
        }
    }
    [Theory, MemberData(nameof(ReachableTicks))]
    public async Task Save_preselects_the_outcome_of_both_final_ticks(string start,bool pc,bool db,string expected) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        if(start!=Synced.Value) await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",start)]));
        var external=new RecordingExternalActions(); FolderChangeRow? row=null;
        var dialogs=new RecordingDialogService {EditFolders=form=>{ row=Assert.Single(form.Rows); return false; }};
        var vm=new PairsViewModel(host,dialogs,external,new(host,external)); await vm.LoadExclusions();
        if(vm.Tick(pair.Definition,"Photos","local")!=pc) await vm.SetIncluded(pair.Definition,"local","Photos",pc);
        if(vm.Tick(pair.Definition,"Photos","remote")!=db) await vm.SetIncluded(pair.Definition,"remote","Photos",db);
        await vm.Save.ExecuteAsync(); Assert.Equal(pc,vm.Tick(pair.Definition,"Photos","local")); Assert.Equal(db,vm.Tick(pair.Definition,"Photos","remote"));
        if(start==expected) { Assert.Null(row); return; }
        Assert.NotNull(row); Assert.Equal(expected,row.Outcome.Value); Assert.Equal(start==Both.Value && expected==Synced.Value,row.ShowChoices);
        if(expected==Synced.Value && start!=Both.Value) Assert.Equal(start==Pc.Value?"Copy from this PC to Dropbox.":"Copy from Dropbox to this PC.",row.Explanation);
        if(expected==Dropbox.Value) Assert.Contains("Recycle Bin",row.Explanation);
        if(start==Both.Value && expected==Pc.Value) {
            Assert.Contains("Remove from Dropbox",row.Explanation); row.Outcome=Synced; Assert.True(row.ShowChoices);
            Assert.Equal(FirstRunPolicy.NewestWins,row.Choices.Differs.Rule); Assert.Equal(FolderStateChange.Respect,row.Choices.OneSide.Value);
            row.Outcome=Pc; Assert.False(row.ShowChoices); Assert.Contains("Remove from Dropbox",row.Explanation);
        }
        Assert.Equal(start==Synced.Value?0:1,host.Pairs.Single().Definition.Rules.Exclusions.Count);
    }
    [Theory]
    [InlineData(FolderStateChange.NotSynced,true,false,true,FolderStateChange.PcOnly)]
    [InlineData(FolderStateChange.PcOnly,false,false,false,FolderStateChange.NotSynced)]
    public async Task Child_changes_only_the_selected_tick_of_its_inherited_state(string start,bool tick,bool pc,bool dropbox,string expected) {
        const string child="Parent/Child", sibling="Parent/Sibling";
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Parent",start)]));
        var external=new RecordingExternalActions(); FolderChangeRow? row=null;
        var dialogs=new RecordingDialogService {EditFolders=form=>{row=Assert.Single(form.Rows); return false;}};
        var vm=new PairsViewModel(host,dialogs,external,new(host,external)); await vm.LoadExclusions();
        await vm.SetIncluded(pair.Definition,"remote",child,tick);
        Assert.Equal(pc,vm.Tick(pair.Definition,child,"local")); Assert.Equal(dropbox,vm.Tick(pair.Definition,child,"remote"));
        Assert.False(vm.Tick(pair.Definition,sibling,"local")); Assert.Equal(start==Pc.Value,vm.Tick(pair.Definition,sibling,"remote"));
        await vm.Save.ExecuteAsync(); Assert.NotNull(row); Assert.Equal(child,row.Path); Assert.Equal(start,row.Current.Value); Assert.Equal(expected,row.Outcome.Value);
        Assert.Equal("Parent",Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Path);
    }
    [Fact]
    public async Task Lost_preview_reply_after_an_outcome_change_leaves_rules_unchanged() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a");
        var host=new ReleasedCommandHost([pair]);
        var dialogs=new RecordingDialogService { EditFolders=form=>{
            Assert.True(form.Ready);
            host.LoseNextReply=true;
            Assert.Single(form.Rows).Outcome=Dropbox;
            Assert.False(form.Ready);
            return true;
        }};
        var reply=await FolderSave.Confirm(host,dialogs,pair.Definition.Id,[new("Photos",Synced,Both)]);
        Assert.Null(reply);
        Assert.Equal(2,host.Sends);
        Assert.Equal(pair.Definition.Rules,Assert.Single(host.Pairs).Definition.Rules);
    }
    [Fact]
    public async Task The_two_trees_edit_one_batch_and_discard_restores_the_saved_ticks() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService(); var vm=new PairsViewModel(host,dialogs,external,new(host,external));
        var sends=host.Sends;
        await vm.SetIncluded(pair.Definition,"local","Photos",false); Assert.False(vm.Tick(pair.Definition,"Photos","local")); Assert.True(vm.Tick(pair.Definition,"Photos","remote"));
        await vm.SetIncluded(pair.Definition,"remote","photos",false); Assert.False(vm.Tick(pair.Definition,"Photos","remote")); Assert.Null(vm.Tick(pair.Definition,"","local"));
        await vm.SetIncluded(pair.Definition,"local","Photos/Sub",true); Assert.True(vm.Tick(pair.Definition,"Photos/Sub","local"));
        Assert.Equal(sends,host.Sends); await vm.Discard.ExecuteAsync(); Assert.True(vm.Tick(pair.Definition,"Photos","local")); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions);
        await vm.SetIncluded(pair.Definition,"remote","Photos",false); await vm.Save.ExecuteAsync(); Assert.Equal(sends+2,host.Sends);
        var rule=Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions); Assert.Equal(global::SyncShark.Core.Contracts.Kept.Remote,rule.Kept);
        await vm.LoadExclusions(); Assert.Equal(Dropbox.Text,Assert.Single(vm.ExcludedPaths).Subtitle);
    }
    [Fact]
    public void Rejoin_labels_counts_and_leaves_the_choice_pair_to_the_engine() {
        var row=new FolderChangeRow("Photos",Both,Synced);
        row.ApplyPreview(new("Photos","both","both",false,"synced",FolderStateOutcome.SyncAgain,12,1000,FolderStateOutcome.LastKnown,["synced","pc","dropbox","both"],[]));
        Assert.Contains("Last known",row.Counts); Assert.Contains("12 files",row.Counts); Assert.True(row.ShowChoices);
        var choices=row.Choices; Assert.Equal(FolderStateChange.Respect,choices.OneSide.Value);
        // The engine refuses Newest wins with Match exactly; its reason replaces the effect while the choice is made, and the choice stays.
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.DropboxWins);
        var match=choices.OneSideOptions.Single(o=>o.Value==FolderStateChange.Match); choices.OneSide=match; Assert.Equal("For items with no sync record, move PC-only items to the Recycle Bin and copy Dropbox-only items to this PC.",choices.OneSideEffect);
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.NewestWins); Assert.Equal(match,choices.OneSide);
        Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.MatchNeedsWinner),choices.OneSideEffect);
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.LocalWins); Assert.Equal("For items with no sync record, delete Dropbox-only items from Dropbox and copy PC-only items to Dropbox.",choices.OneSideEffect);
        row.Outcome=Dropbox; row.ApplyPreview(new("Photos","synced","synced",false,"dropbox",FolderStateOutcome.RemovePc,2,1000,FolderStateOutcome.Current,["synced","pc","dropbox","both"],["Photos/Child"]));
        Assert.False(row.ShowChoices); Assert.Contains("Recycle Bin",row.Explanation); Assert.DoesNotContain("Last known",row.Counts); Assert.Contains("Photos/Child",row.Nested);
    }
    [Theory, InlineData(FolderStateChange.PcOnly,FolderStateOutcome.RemoveDropbox), InlineData(FolderStateChange.DropboxOnly,FolderStateOutcome.RemovePc)]
    public void Known_counts_label_files_to_remove_in_either_direction(string state,string outcome) {
        var row=new FolderChangeRow("Photos",Both,State(state));
        row.ApplyPreview(new("Photos",Both.Value,Both.Value,false,state,outcome,2,1000,FolderStateOutcome.LastKnown,[state],[]));
        Assert.StartsWith("Last known: 2 files",row.Counts); Assert.EndsWith(" to remove.",row.Counts);
    }
    [Fact]
    public async Task One_sided_rejoin_has_no_chooser_and_only_both_copies_show_the_icon() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","dropbox"),new("Documents","both")]));
        var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService(); var vm=new PairsViewModel(host,dialogs,external,new(host,external)); await vm.LoadExclusions();
        var root=new FolderNode(vm,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true,explorer:true); vm.RemoteTree[0]=root; await root.Load.ExecuteAsync(); Assert.True(root.Nodes.Single(n=>n!.Name=="Documents")!.NotSynced); Assert.False(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        dialogs.EditFolders=form=>{var row=Assert.Single(form.Rows); Assert.False(row.ShowChoices); Assert.Equal("Copy from Dropbox to this PC.",row.Explanation); Assert.DoesNotContain(Pc,row.Outcomes); return true;};
        await vm.ExcludedPaths.Single(r=>r.Title=="Photos").PrimaryCommand.ExecuteAsync(); await vm.Save.ExecuteAsync(); Assert.Equal("Documents",Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Path);
    }
    [Fact]
    public async Task Saving_not_synced_shows_the_badge_in_an_already_expanded_tree() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        var external=new RecordingExternalActions(); var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external)); await vm.LoadExclusions();
        var root=new FolderNode(vm,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true,explorer:true); vm.RemoteTree[0]=root; await root.Load.ExecuteAsync(); Assert.False(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        var sibling=root.Nodes.Single(n=>n!.Name=="Documents")!; sibling.Expanded=true; await sibling.Load.ExecuteAsync(); var children=sibling.Nodes; Assert.NotEmpty(children);
        await vm.SetIncluded(pair.Definition,"local","Photos",false); await vm.SetIncluded(pair.Definition,"remote","Photos",false); Assert.True(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced); await vm.Save.ExecuteAsync();
        Assert.Equal(global::SyncShark.Core.Contracts.Kept.Both,Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Kept);
        Assert.True(vm.RemoteTree.Single().Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        Assert.Same(sibling,root.Nodes.Single(n=>n!.Name=="Documents")); Assert.True(sibling.Expanded); Assert.Same(children,sibling.Nodes);
    }
    [Theory, InlineData(FolderStateChange.PcOnly, nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox)), InlineData(FolderStateChange.DropboxOnly, nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc))]
    public async Task Reappeared_copy_offers_both_one_side_outcomes(string stored,string code) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",stored)]));
        var external=new RecordingExternalActions(); var editor=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await editor.LoadExclusions();
        var local=new FolderNode(editor,pair.Definition,"local",pair.Definition.LocalRoot,"Pair",true,explorer:true); var remote=new FolderNode(editor,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true,explorer:true);
        var kept=stored==FolderStateChange.PcOnly?local:remote;
        await kept.Load.ExecuteAsync(); Assert.False(kept.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        host.Items("p").Add((new ItemInfo("Photos",Code:code),false));
        editor.NewListingSnapshot();
        foreach(var root in new[]{local,remote}) {
            await root.Load.ExecuteAsync();
            var node=root.Nodes.Single(n=>n!.Name=="Photos")!;
            Assert.True(node.NotSynced); Assert.False(node.Included);
            Assert.False(root.Nodes.Single(n=>n!.Name=="Documents")!.NotSynced);
        }
        var row=new FolderChangeRow("Photos",Both,Synced); var save=new FolderSave(host,"p",[row]); await save.Preview();
        Assert.True(save.Ready); Assert.Equal(Both,row.Current); Assert.Contains(Pc,row.Outcomes); Assert.Contains(Dropbox,row.Outcomes);
        Assert.Equal(stored=="pc"?global::SyncShark.Core.Contracts.Kept.Local:global::SyncShark.Core.Contracts.Kept.Remote,Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Kept);
    }
    [Theory, InlineData(true), InlineData(false)]
    public async Task Special_notice_actions_target_the_exact_folder(bool sync) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a");var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","pc")])); var notice=new ItemInfo("Photos",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox),Actions:["syncAgain","keepNotSynced"]);host.Items("p").Add((notice,false));
        var dialogs=new RecordingDialogService{EditFolders=form=>{var row=Assert.Single(form.Rows);Assert.Equal(Both,row.Current);Assert.Equal(sync,row.ShowChoices);return true;}};
        var vm=new NoticesViewModel(host,dialogs){Row=notice}; Assert.True(vm.SyncAgain.CanExecute(null)); Assert.True(vm.KeepNotSynced.CanExecute(null)); Assert.False(vm.Exclude.CanExecute(null));
        await (sync?vm.SyncAgain:vm.KeepNotSynced).ExecuteAsync(); var rules=host.Pairs.Single().Definition.Rules.Exclusions;
        if(sync) Assert.Empty(rules); else Assert.Equal(global::SyncShark.Core.Contracts.Kept.Both,Assert.Single(rules).Kept);
    }
}
