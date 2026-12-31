using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Folder ticks from the click to the Save box, and what each outcome offers and says.</summary>
public sealed class FolderChangeTests
{
    /// <summary>Only a definition change should invalidate the cached folder rules and listings.</summary>
    [Fact]
    public async Task Activity_updates_the_card_without_reloading_folder_rules_or_listings() {
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account");
        a=a with {Definition=a.Definition with {Rules=a.Definition.Rules with {Exclusions=[new("Child")]}}};
        var host=new StatusPairsHost(new([a])); host.Set(a); int listings=0; host.Sent=o=>{if(o is FolderChildren) listings++;};
        var page=Page(host,new RecordingDialogService());
        await page.LoadExclusions(); await page.Folders.Listing("local",a.Definition.LocalRoot); var prior=listings; Assert.NotEqual(0,prior);
        var updates=new List<string?>(); page.PropertyChanged+=(_,e)=>updates.Add(e.PropertyName);
        var activity=new global::SyncShark.Core.Contracts.PairActivityInfo(global::SyncShark.Core.Contracts.PairActivityKind.Compare);
        host.Set(a with {Activity=activity}); page.Refresh(); Assert.False(page.Tick(a.Definition,"Child","local"));
        Assert.DoesNotContain(nameof(page.LoadingExclusions),updates); Assert.DoesNotContain(nameof(page.ExcludedPaths),updates);
        Assert.Equal(activity,Assert.Single(page.Pairs).Facts.Activity);
        await page.Folders.Listing("local",a.Definition.LocalRoot); Assert.Equal(prior,listings);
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
        FolderChangeRow? row=null;
        var dialogs=new RecordingDialogService {EditFolders=form=>{
            row=Assert.Single(form.Rows);
            if(start==Both.Value && expected==Pc.Value) {
                row.Selection=Synced; var synced=Assert.Single(form.Rows); Assert.True(synced.ShowChoices);
                Assert.Equal(FirstRunPolicy.NewestWins,synced.Choices.Differs.Rule); Assert.Equal(FolderStateChange.Respect,synced.Choices.OneSide.Value);
                synced.Selection=Pc; row=Assert.Single(form.Rows); Assert.False(row.ShowChoices);
            }
            return false;
        }};
        var vm=Page(host,dialogs); await vm.LoadExclusions();
        if(vm.Tick(pair.Definition,"Photos","local")!=pc) await Click(vm,"local","Photos");
        if(vm.Tick(pair.Definition,"Photos","remote")!=db) await Click(vm,"remote","Photos");
        await vm.Save.ExecuteAsync(); Assert.False(vm.HasError); Assert.Equal(pc,vm.Tick(pair.Definition,"Photos","local")); Assert.Equal(db,vm.Tick(pair.Definition,"Photos","remote"));
        if(start==expected) { Assert.Null(row); return; }
        Assert.NotNull(row); Assert.Equal(expected,row.Outcome.Value); Assert.Equal(start==Both.Value && expected==Synced.Value,row.ShowChoices);
        if(expected==Synced.Value && start!=Both.Value) Assert.Equal(start==Pc.Value?"Copy from this PC to Dropbox.":"Copy from Dropbox to this PC.",row.Explanation);
        if(expected==Dropbox.Value) Assert.Equal("The copy of Photos on this PC goes to Sync Shark's bin. The folder stays in Dropbox.",row.Explanation);
        if(start==Both.Value && expected==Pc.Value) Assert.StartsWith("Sync Shark removes the copy of Photos from Dropbox. The folder stays on this PC.",row.Explanation);
        Assert.Equal(start==Synced.Value?0:1,host.Pairs.Single().Definition.Rules.Exclusions.Count);
    }
    /// <summary>One click on a child's Dropbox tick changes that tick only, from whatever the child inherited. The Save asks for the folder, which syncs
    /// again, and for each item in it with the state it has now and its new one; an item that comes later syncs. The box shows these states and
    /// offers each reachable choice. An item that now only one side keeps still has to sync with its folder, so its other copy waits.</summary>
    [Theory]
    [InlineData(FolderStateChange.NotSynced,false,true,FolderStateChange.PcOnly)]
    [InlineData(FolderStateChange.PcOnly,false,false,FolderStateChange.NotSynced)]
    public async Task Child_changes_only_the_selected_tick_of_its_inherited_state(string start,bool pc,bool dropbox,string expected) {
        const string folder="Documents", child=folder+"/Child", sibling=folder+"/Notes.txt"; // The sample host lists the sibling.
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new(folder,start)]));
        FolderChangeRow[]? rows=null; var confirm=false;
        var dialogs=new RecordingDialogService {EditFolders=form=>{rows=form.Rows; return confirm;}};
        var vm=Page(host,dialogs); await vm.LoadExclusions();
        await Click(vm,"remote",child);
        Assert.Equal(pc,vm.Tick(pair.Definition,child,"local")); Assert.Equal(dropbox,vm.Tick(pair.Definition,child,"remote"));
        Assert.False(vm.Tick(pair.Definition,sibling,"local")); Assert.Equal(start==Pc.Value,vm.Tick(pair.Definition,sibling,"remote"));
        await vm.Save.ExecuteAsync(); Assert.NotNull(rows);
        Assert.Equal([(folder,start,Synced.Value),(child,start,expected),(sibling,start,start)],rows.Select(r=>(r.Path,r.Current.Value,r.Outcome.Value)));
        Assert.Equal((folder,start),Shown().Single());
        Assert.True(rows[0].PartlyTicked); Assert.Null(rows[0].Selection);
        Assert.All(rows,row=>{ Assert.Contains(row.Outcome,row.Outcomes); Assert.Contains(Synced,row.Outcomes); });
        Assert.Equal([start==Both.Value,false,false],rows.Select(row=>row.ShowChoices));
        // The sibling stays as it was, but what is chosen for a folder can remove files in it: its own row promises nothing.
        Assert.Equal("",rows[2].Explanation);
        confirm=true; await vm.Save.ExecuteAsync(); Assert.Equal([(child,expected),(sibling,start)],Shown().Order());
        global::SyncShark.Core.Contracts.PendingRemoval[] waiting=expected==Pc.Value?[new(child,global::SyncShark.Core.Contracts.Side.Remote)]:[];
        Assert.Equal(waiting,Rules().Removals); Assert.Equal(2-waiting.Length,Rules().Exclusions.Count);
        foreach(var side in new[]{"local","remote"}) Assert.True(vm.Tick(pair.Definition,folder+"/Later",side));
        global::SyncShark.Core.Contracts.PairRules Rules()=>host.Pairs.Single().Definition.Rules;
        IEnumerable<(string,string)> Shown()=>Rules().Shown.Select(rule=>(rule.Path,FolderDraft.StoredState(rule)));
    }
    /// <summary>First-sync choices that the host refuses close Confirm and stay on screen to be corrected: for an item that has a rule of its own and is saved
    /// with a folder above it, and for a row that stands alone, also after that had another new state for a while.</summary>
    [Fact]
    public async Task Refused_choices_close_confirm_until_they_are_corrected() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Documents",FolderStateChange.DropboxOnly),new("Documents/Sub/Child",FolderStateChange.NotSynced),new("Documents2",FolderStateChange.NotSynced)]));
        FolderChangeRow folder=new("Documents",Dropbox,Synced), child=new("Documents/Sub/Child",Both,Synced), alone=new("Documents2",Both,Synced);
        var save=new FolderSave(host,"p",[folder,child,alone]); await save.Preview(); Assert.True(save.Ready); Assert.False(folder.ShowChoices);
        Assert.All(save.Rows,row=>Assert.Contains(Synced,row.Outcomes)); Assert.Equal(4,alone.Outcomes.Count);
        Match(child); Correct(child);
        Match(alone); alone.Outcome=Dropbox; Assert.True(save.Ready); Assert.False(alone.ShowChoices);
        alone.Outcome=Synced; Refused(alone); Correct(alone);
        void Match(FolderChangeRow row) { row.Choices.OneSide=row.Choices.OneSideOptions.Single(o=>o.Value==FolderStateChange.Match); Refused(row); }
        void Refused(FolderChangeRow row) { Assert.False(save.Ready); Assert.True(save.HasError); Assert.Equal(Synced,row.Outcome); Assert.True(row.ShowChoices); }
        void Correct(FolderChangeRow row) { row.Choices.Differs=row.Choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.LocalWins); Assert.True(save.Ready); }
    }
    /// <summary>The final choice collapses the split; Cancel leaves the two original ticks and their exception in the editor.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Last_child_back_to_not_synced_saves_the_whole_folder_only_after_yes(bool accept) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new RecordingHost(new([pair]));
        var dialogs=new RecordingDialogService(); var page=Page(host,dialogs);
        await Click(page,"local","Photos"); await Click(page,"remote","Photos"); await Click(page,"remote","Photos/Spring");
        dialogs.EditFolders=form=>{
            var child=form.Rows.Single(row=>row.Path=="Photos/Spring"); Assert.Equal(Pc,child.Selection);
            child.Selection=null; child.Selection=Pc; Assert.Single(host.Sent.OfType<SetExclusion>());
            child.Selection=Both; return accept;
        };
        await page.Save.ExecuteAsync(); Assert.False(page.HasError);
        var batches=host.Sent.OfType<SetExclusion>().ToArray(); Assert.Equal(accept?3:2,batches.Length);
        Assert.True(batches[0].Preview && batches[1].Preview); Assert.Equal(!accept,batches[^1].Preview);
        var last=Assert.Single(batches[^1].Rows); Assert.Equal(("Photos",Both.Value),(last.Path,last.State));
        Assert.Equal(accept?FolderStateOutcome.StopSync:null,last.Outcome); Assert.Equal(!accept,page.Edited);
        Assert.Equal(accept?false:(bool?)null,page.Tick(pair.Definition,"Photos","remote"));
        Assert.False(page.Tick(pair.Definition,"Photos/Later","local")); Assert.Equal(!accept,page.Tick(pair.Definition,"Photos/Spring","remote"));
    }
    /// <summary>A failed listing restores the last preview, never an invalid answer. A hidden winner returns with its path.</summary>
    [Fact]
    public async Task Failed_choice_keeps_the_previous_answers_and_confirm_eligibility() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var inner=new ReleasedCommandHost([pair]);
        await inner.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",Both.Value),new("Documents",Both.Value)]));
        var host=new RecordingHost(inner); var dialogs=new RecordingDialogService(); var page=Page(host,dialogs);
        foreach(var path in new[]{"Photos","Documents"}) { await Click(page,"local",path); await Click(page,"remote",path); }
        var observed=new List<(bool Ready,bool Failed,Option? Selection)>(); using var log=new FailureLog();
        dialogs.EditFolders=form=>{
            FolderChangeRow Photo()=>form.Rows.Single(row=>row.Path=="Photos");
            var choices=Photo().Choices; choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.LocalWins);
            Photo().Selection=Pc; Assert.False(Photo().ShowChoices); Photo().Selection=Synced;
            Assert.Same(choices,Photo().Choices); Assert.Equal(FirstRunPolicy.LocalWins,Photo().Choices.Differs.Rule);
            FolderChangeRow Other()=>form.Rows.Single(row=>row.Path=="Documents");
            host.Listing=read=>read.Side=="remote" ? new(ApiResult.Unavailable) : null;
            void TryChange() { Other().Selection=Pc; observed.Add((form.Ready,form.HasError,Other().Selection)); }
            // Both folders share their root listing. A new snapshot makes this a real failed read.
            page.Folders.NewListingSnapshot(); TryChange();
            choices.OneSide=choices.OneSideOptions.Single(o=>o.Value==FolderStateChange.Match);
            choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.NewestWins);
            TryChange(); choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.LocalWins);
            return true;
        };
        await page.Save.ExecuteAsync(); Assert.False(page.HasError);
        Assert.Equal([true,false],observed.Select(x=>x.Ready)); Assert.All(observed,x=>{ Assert.True(x.Failed); Assert.Equal(Synced,x.Selection); });
        var save=Assert.Single(host.Sent.OfType<SetExclusion>(),batch=>!batch.Preview);
        var photo=save.Rows.Single(row=>row.Path=="Photos"); Assert.Equal(("pc",FolderStateChange.Match),(photo.Differs,photo.OneSide));
        Assert.All(save.Rows,row=>Assert.Equal(FolderStateOutcome.SyncAgain,row.Outcome));
    }
    /// <summary>After a stale confirmation, the new question and its next edit must both use the replacement listing.</summary>
    [Fact]
    public async Task Stale_confirm_relists_before_another_edit_and_requires_another_yes() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a").Definition;
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) { SaveReply=new(ApiResult.Refused,Reason:ApiResult.Stale) };
        var dialogs=new RecordingDialogService(); var page=Page(host,dialogs); var shown=new List<string[]>();
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("B",true),new("C",true)}));
        await Click(page,"local","A"); await Click(page,"remote","A"); await Click(page,"remote","A/B");
        dialogs.EditFolders=form=>{
            shown.Add(form.Rows.Select(row=>row.Path).ToArray());
            if(shown.Count==1) { host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("B",true),new("Later",true)})); return true; }
            form.Rows.Single(row=>row.Path=="A/B").Selection=Dropbox;
            return false;
        };
        await page.Save.ExecuteAsync(); Assert.False(page.HasError); Assert.Equal(2,shown.Count);
        Assert.Contains("A/C",shown[0]); Assert.Equal(["A/B","A/Later"],shown[1]);
        Assert.Equal([true,false,true,true],host.Batches.Select(batch=>batch.Preview));
        Assert.Equal(shown[1],host.Batches.Last().Rows.Select(row=>row.Path)); Assert.Equal(Dropbox.Value,host.Batches.Last().Rows[0].State);
        Assert.True(page.Edited);
    }
    /// <summary>Returning the only edit to the stored state writes no folder batch, even when accepted.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Empty_after_edit_only_clears_confirmed_folder_ticks(bool accept) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new RecordingHost(new([pair]));
        FolderSave? box=null; var dialogs=new RecordingDialogService {EditFolders=form=>{ box=form; form.Rows.Single().Selection=Synced; return accept; }};
        var page=Page(host,dialogs); await Click(page,"local","Photos"); Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "c")); await page.Save.ExecuteAsync();
        Assert.NotNull(box); Assert.Empty(box.Rows); Assert.True(box.Ready); Assert.True(Assert.Single(host.Sent.OfType<SetExclusion>()).Preview);
        Assert.Equal(accept,page.Tick(pair.Definition,"Photos","local")); if(accept) Assert.Single(host.Sent.OfType<PairUpdate>()); else Assert.Empty(host.Sent.OfType<PairUpdate>());
    }
    /// <summary>Cancel during an edit leaves the dialog and editor on their original ticks when the reply arrives.</summary>
    [Fact]
    public async Task Cancel_discards_an_outstanding_listing_before_it_can_preview() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a").Definition; pair=pair with {Rules=pair.Rules with {Exclusions=[new("Photos")]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var pending=new TaskCompletionSource<ApiResult>();
        var dialogs=new RecordingDialogService(); var page=Page(host,dialogs); await Click(page,"local","Photos"); await Click(page,"remote","Photos");
        FolderSave? box=null; Task? choice=null; host.ChildReply=()=>pending.Task;
        dialogs.EditFolders=form=>{ box=form; choice=form.Rows.Single().Choose!(Pc); return false; };
        await page.Save.ExecuteAsync(); Assert.NotNull(box); Assert.False(box.Ready); Assert.False(box.Editable); Assert.NotEmpty(host.Reads);
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Photos",true)}));
        Assert.NotNull(choice); await choice;
        Assert.True(Assert.Single(host.Batches).Preview); Assert.Equal(Synced,Assert.Single(box.Rows).Selection); Assert.True(page.Edited);
    }
    /// <summary>The same click on an item in a folder that is in sync: nothing waits, and only the item gets a rule.</summary>
    [Fact]
    public async Task Child_of_a_folder_in_sync_keeps_one_side_at_once() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        var vm=Page(host,new RecordingDialogService()); await vm.LoadExclusions();
        await Click(vm,"remote","Documents/Child"); await vm.Save.ExecuteAsync();
        var rules=host.Pairs.Single().Definition.Rules; Assert.Empty(rules.Removals);
        Assert.Equal(new global::SyncShark.Core.Contracts.Exclusion("Documents/Child",global::SyncShark.Core.Contracts.Kept.Remote),Assert.Single(rules.Exclusions));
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
        var dialogs=new RecordingDialogService(); var vm=Page(host,dialogs);
        var sends=host.Sends;
        await Click(vm,"local","Photos"); Assert.False(vm.Tick(pair.Definition,"Photos","local")); Assert.True(vm.Tick(pair.Definition,"Photos","remote"));
        await Click(vm,"remote","photos"); Assert.False(vm.Tick(pair.Definition,"Photos","remote")); Assert.Null(vm.Tick(pair.Definition,"","local"));
        await Click(vm,"local","Photos/Sub"); Assert.True(vm.Tick(pair.Definition,"Photos/Sub","local"));
        Assert.Equal(sends,host.Sends); await vm.Discard.ExecuteAsync(); Assert.True(vm.Tick(pair.Definition,"Photos","local")); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions);
        await Click(vm,"remote","Photos"); await vm.Save.ExecuteAsync(); Assert.Equal(sends+2,host.Sends);
        var rule=Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions); Assert.Equal(global::SyncShark.Core.Contracts.Kept.Remote,rule.Kept);
        await vm.LoadExclusions(); Assert.Equal(Dropbox.Text,Assert.Single(vm.ExcludedPaths).Subtitle);
    }
    /// <summary>Windows turns a list entry into text for a screen reader, whichever of the two questions it answers.</summary>
    [Fact]
    public void Every_first_sync_answer_can_be_turned_into_text() {
        var choices=new SyncChoices();
        Assert.All(choices.DiffersOptions.Concat(choices.OneSideOptions),option=>Assert.Contains(option.Text,option.ToString()));
    }
    /// <summary>A folder that syncs again shows no numbers and still asks its first-sync questions; each answer says what it does to files deleted meanwhile.</summary>
    [Fact]
    public void Rejoin_gives_no_count_and_leaves_the_choice_pair_to_the_engine() {
        var row=new FolderChangeRow("Photos",Both,Synced);
        row.ApplyPreview(new("Photos","both","both",false,"synced",FolderStateOutcome.SyncAgain,12,1000,FolderStateOutcome.LastKnown,["synced","pc","dropbox","both"],[]));
        Assert.Equal("",row.Counts); Assert.True(row.ShowChoices);
        var choices=row.Choices; Assert.Equal(FolderStateChange.Respect,choices.OneSide.Value);
        // A folder that syncs again speaks of files deleted meanwhile and ends with the one warning; a pair's first sync says what is copied and no warning.
        const string Warning = " Leave this folder alone until this finishes. Anything you add, change, rename or delete before then can be undone or end up in a bin.";
        Assert.EndsWith(" If you deleted a file on one side while sync was off, its unchanged copy on the other side will also be deleted." + Warning,choices.OneSideEffect);
        Assert.Contains(" Files copy across unless ",new SyncChoices().OneSideEffect);
        Assert.DoesNotContain("Leave this folder alone",new SyncChoices().OneSideEffect);
        // The engine refuses Newest wins with Match exactly; its reason replaces the effect while the choice is made, and the choice stays.
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.DropboxWins);
        var match=choices.OneSideOptions.Single(o=>o.Value==FolderStateChange.Match);
        choices.OneSide=match;
        Assert.Equal("Files only in Dropbox copy to this PC. Files only on this PC go to Sync Shark’s bin. Leave this folder alone until this finishes. Anything you add, change, rename or delete before then can be undone or end up in a bin.",choices.OneSideEffect);
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.NewestWins); Assert.Equal(match,choices.OneSide);
        Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.MatchNeedsWinner),choices.OneSideEffect);
        Assert.DoesNotContain("Leave this folder alone",choices.OneSideEffect);
        choices.Differs=choices.DiffersOptions.Single(o=>o.Rule==FirstRunPolicy.LocalWins);
        Assert.Equal("Files only on this PC copy to Dropbox. Files only in Dropbox are removed from Dropbox. Leave this folder alone until this finishes. Anything you add, change, rename or delete before then can be undone or end up in a bin.",choices.OneSideEffect);
        row.Outcome=Dropbox; row.ApplyPreview(new("Photos","synced","synced",false,"dropbox",FolderStateOutcome.RemovePc,2,1000,FolderStateOutcome.Current,["synced","pc","dropbox","both"],["Photos/Child"]));
        Assert.False(row.ShowChoices); Assert.Equal("The copy of Photos on this PC goes to Sync Shark's bin. The folder stays in Dropbox.",row.Explanation); Assert.DoesNotContain("Last known",row.Counts); Assert.Contains("Photos/Child",row.Nested);
    }
    [Theory, InlineData(FolderStateChange.PcOnly,FolderStateOutcome.RemoveDropbox), InlineData(FolderStateChange.DropboxOnly,FolderStateOutcome.RemovePc)]
    public void Known_counts_label_files_to_remove_in_either_direction(string state,string outcome) {
        var row=new FolderChangeRow("Photos",Both,State(state));
        row.ApplyPreview(new("Photos",Both.Value,Both.Value,false,state,outcome,2,1000,FolderStateOutcome.LastKnown,[state],[]));
        Assert.StartsWith("Last known: 2 files, ",row.Counts); Assert.EndsWith(", without ignored files. Ignored files inside can be removed too.",row.Counts);
    }
    [Fact]
    public async Task One_sided_rejoin_has_no_chooser_and_only_both_copies_show_the_icon() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","dropbox"),new("Documents","both")]));
        var dialogs=new RecordingDialogService(); var vm=Page(host,dialogs); await vm.LoadExclusions();
        var root=new FolderNode(vm,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true); vm.Folders.RemoteTree[0]=root; await root.Load.ExecuteAsync(); Assert.True(root.Nodes.Single(n=>n!.Name=="Documents")!.NotSynced); Assert.False(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        dialogs.EditFolders=form=>{var row=Assert.Single(form.Rows); Assert.False(row.ShowChoices); Assert.Equal("Copy from Dropbox to this PC.",row.Explanation); Assert.DoesNotContain(Pc,row.Outcomes); return true;};
        await vm.ExcludedPaths.Single(r=>r.Title=="Photos").PrimaryCommand.ExecuteAsync(); await vm.Save.ExecuteAsync(); Assert.Equal("Documents",Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Path);
    }
    [Fact]
    public async Task Saving_not_synced_shows_the_badge_in_an_already_expanded_tree() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        var vm=Page(host,new RecordingDialogService()); await vm.LoadExclusions();
        var root=new FolderNode(vm,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true); vm.Folders.RemoteTree[0]=root; await root.Load.ExecuteAsync(); Assert.False(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        var sibling=root.Nodes.Single(n=>n!.Name=="Documents")!; sibling.Expanded=true; await sibling.Load.ExecuteAsync(); var children=sibling.Nodes; Assert.NotEmpty(children);
        await Click(vm,"local","Photos"); await Click(vm,"remote","Photos"); Assert.True(root.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced); await vm.Save.ExecuteAsync();
        Assert.Equal(global::SyncShark.Core.Contracts.Kept.Both,Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Kept);
        Assert.True(vm.Folders.RemoteTree.Single().Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        Assert.Same(sibling,root.Nodes.Single(n=>n!.Name=="Documents")); Assert.True(sibling.Expanded); Assert.Same(children,sibling.Nodes);
    }
    [Theory, InlineData(FolderStateChange.PcOnly, nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox)), InlineData(FolderStateChange.DropboxOnly, nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc))]
    public async Task Reappeared_copy_offers_both_one_side_outcomes(string stored,string code) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",stored)]));
        var editor=Page(host,new RecordingDialogService());
        await editor.LoadExclusions();
        var local=new FolderNode(editor,pair.Definition,"local",pair.Definition.LocalRoot,"Pair",true); var remote=new FolderNode(editor,pair.Definition,"remote",pair.Definition.RemoteRoot,"Pair",true);
        var kept=stored==FolderStateChange.PcOnly?local:remote;
        await kept.Load.ExecuteAsync(); Assert.False(kept.Nodes.Single(n=>n!.Name=="Photos")!.NotSynced);
        host.Items("p").Add((new ItemInfo("Photos",Code:code),false));
        editor.Folders.NewListingSnapshot();
        foreach(var root in new[]{local,remote}) {
            await root.Load.ExecuteAsync();
            var node=root.Nodes.Single(n=>n!.Name=="Photos")!;
            Assert.True(node.NotSynced); Assert.False(node.Included);
            Assert.False(root.Nodes.Single(n=>n!.Name=="Documents")!.NotSynced);
        }
        var row=new FolderChangeRow("Photos",Both,Synced); var save=new FolderSave(host,"p",[row]); await save.Preview();
        Assert.True(save.Ready); Assert.Equal(Both,row.Current); Assert.False(row.ShowChoices); Assert.Contains(Pc,row.Outcomes); Assert.Contains(Dropbox,row.Outcomes);
        Assert.Equal(stored=="pc"?global::SyncShark.Core.Contracts.Kept.Local:global::SyncShark.Core.Contracts.Kept.Remote,Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Kept);
    }
    /// <summary>Sync Again names the two folders the user saw, so a pair whose folders changed meanwhile refuses it.</summary>
    [Fact]
    public async Task Sync_again_from_a_notice_carries_the_folders_shown() {
        var roots=new global::SyncShark.Core.Contracts.RootIds(1,"file","id:shown","ns");
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); pair=pair with {Definition=pair.Definition with {Roots=roots}};
        var host=new StatusPairsHost(new([pair])); host.Set(pair); await host.Call(Massdex.SyncShark.Desktop.Host.HostMethods.PairSetExclusion,new SetExclusion("p",[new("Photos","pc")])); var saves=new List<SetExclusion>(); host.Sent=o=>{if(o is SetExclusion save) saves.Add(save);};
        var notice=new ItemInfo("Photos",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox),Actions:["syncAgain"]);
        var vm=new NoticesViewModel(host,new RecordingDialogService{EditFolders=_=>true},new RecordingExternalActions());
        await vm.SyncAgain.ExecuteAsync(vm.ToRow(pair,notice,false).Target);
        Assert.Equal([true,false],saves.Select(s=>s.Preview)); Assert.All(saves,s=>Assert.Equal(roots,s.ExpectedRoots));
    }
    /// <summary>Sync Again from a notice uses the notice's own pair, so its question shows Google Drive's words also while the page's filter shows a Dropbox pair.</summary>
    [Fact]
    public async Task Sync_again_from_a_notice_shows_the_words_of_its_pair_while_the_filter_shows_another() {
        var drive=TestHost.Pair("d","Drive",@"C:\Drive","/Drive","drive-account");
        drive=drive with {Definition=drive.Definition with {Provider=global::SyncShark.Core.Contracts.PairDef.GoogleDrive,RemoteRoot="/",RemoteRootId="folder-id"}};
        var filter=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");
        var host=new ReleasedCommandHost([filter,drive]);
        await host.Call("pair.setExclusion",new SetExclusion("d",[new("Photos","pc")]));
        var notice=new ItemInfo("Photos",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox),Actions:["syncAgain"]);
        host.Items("d").Add((notice,false));
        FolderChangeRow? row=null;
        var dialogs=new RecordingDialogService { EditFolders=form => {
            row=Assert.Single(form.Rows);
            return false;
        } };
        var vm=new NoticesViewModel(host,dialogs,new RecordingExternalActions());
        vm.ShowVisible(filter);
        await vm.SyncAgain.ExecuteAsync(vm.ToRow(drive,notice,false).Target);
        Assert.Equal("Files on this PC are not sent to Google Drive.",row!.Explanation);
        Assert.Equal("Files only in Google Drive copy to this PC. Files only on this PC stay here and are not sent to Google Drive."+Environment.NewLine+"The newer version wins. If the times don't tell us which is newer, Google Drive wins.",row.Nested);
    }
    [Theory, InlineData(true), InlineData(false)]
    public async Task Special_notice_actions_target_the_exact_folder(bool sync) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a");var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","pc")])); var notice=new ItemInfo("Photos",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox),Actions:["syncAgain","keepNotSynced"]);host.Items("p").Add((notice,false));
        var dialogs=new RecordingDialogService{EditFolders=form=>{var row=Assert.Single(form.Rows);Assert.Equal(Both,row.Current);Assert.False(row.ShowChoices);if(sync){Assert.Equal("Copy from this PC to Dropbox.",row.Explanation);Assert.Equal(ClientText.Get(ClientKey.KeepEverythingEffect)+Environment.NewLine+ClientText.Get(ClientKey.FirstSyncNewestEffect),row.Nested);}return true;}};
        var vm=new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.ShowVisible(pair); vm.Detail=vm.ToRow(pair,notice,false); Assert.True(vm.SyncAgain.CanExecute(null)); Assert.True(vm.KeepNotSynced.CanExecute(null)); Assert.False(vm.Exclude.CanExecute(null));
        await (sync?vm.SyncAgain:vm.KeepNotSynced).ExecuteAsync(); var rules=host.Pairs.Single().Definition.Rules.Exclusions;
        if(sync) Assert.Empty(rules); else Assert.Equal(global::SyncShark.Core.Contracts.Kept.Both,Assert.Single(rules).Kept);
    }
}
