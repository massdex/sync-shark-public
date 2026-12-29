using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using TextKey = SyncShark.Core.Contracts.TextKey;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeStateActionTests
{
    private const string InUse = "FailLocalInUse";

    [Fact]
    public async Task A_filtered_set_that_fits_gets_one_preview_and_one_confirm_of_exactly_the_previewed_rows()
    {
        var (vm, host, dialogs) = await Open();
        await Choose(vm,"Open in another app");
        host.Preview = input => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync"),Outcome("a/2","changed")],null));
        await vm.Exclude.ExecuteAsync(vm.Choices);
        var preview = Assert.Single(host.Saves,s => s.Preview);
        Assert.Equal(("reason",InUse,"both"),(preview.GroupBy,preview.Group,preview.State)); Assert.Empty(preview.Rows);
        var request = Assert.Single(dialogs.Confirmations);
        Assert.Equal("Exclude 1 items",request.ConfirmText); Assert.Contains("Changed since the preview",request.Message);
        var confirm = Assert.Single(host.Saves,s => !s.Preview);
        Assert.Equal([("a/1","both",InUse,"stopSync")],confirm.Rows.Select(r => (r.Path,r.State,r.Notice,r.Outcome)));
        Assert.Null(vm.ErrorMessage); Assert.Equal("Done: 1 items. · 4 current notices",vm.ActionText);

        // A refusal on this PC is shown and never confirmed.
        host.Saves.Clear(); dialogs.Confirmations.Clear();
        await Choose(vm,"Invalid name");
        host.Preview = input => Reply(new Page<FolderStateOutcome>([Outcome("m","onPc"),Outcome("n","removePc")],null));
        await vm.KeepDropboxOnly.ExecuteAsync(vm.Choices);
        Assert.Equal(("reason","FailNameForbidden"),(host.Saves.First().GroupBy,host.Saves.First().Group));
        var keep=Assert.Single(dialogs.Confirmations); Assert.Equal("Keep in Dropbox Only",keep.Title);
        Assert.Equal("Keep 1 items in Dropbox only",keep.ConfirmText);
        Assert.Equal([("n","FailNameForbidden")],host.Saves.Last().Rows.Select(r => (r.Path,r.Notice)));
    }

    [Fact]
    public async Task A_set_too_large_for_one_step_shows_select_fewer_and_writes_nothing()
    {
        var (vm, host, dialogs) = await Open();
        await Choose(vm,"Open in another app");
        foreach (Func<SetExclusion,ApiResult> preview in new Func<SetExclusion,ApiResult>[] {
            _ => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync")],"a/1")),
            _ => new(ApiResult.Unrepresentable),
            _ => throw new System.IO.InvalidDataException("message") })
        {
            host.Preview = preview; host.Saves.Clear();
            await vm.Exclude.ExecuteAsync(vm.Choices);
            Assert.Equal("Too many items for one step. Select fewer.",vm.ErrorMessage);
            Assert.DoesNotContain(host.Saves,s => !s.Preview); Assert.Empty(dialogs.Confirmations);
        }
    }

    /// <summary>When every chosen notice is gone before the question, the message says that they changed; rows that are refused keep their own reason.</summary>
    [Fact]
    public async Task A_set_whose_notices_are_all_gone_says_that_they_changed()
    {
        var (vm, host, dialogs) = await Open();
        await Choose(vm,"Invalid name");
        host.Preview = _ => Reply(new Page<FolderStateOutcome>([],null));
        await vm.KeepDropboxOnly.ExecuteAsync(vm.Choices);
        Assert.Equal("Changed since the preview. Nothing was done.",vm.ErrorMessage);
        host.Preview = _ => Reply(new Page<FolderStateOutcome>([Outcome("m","onPc")],null));
        await vm.KeepDropboxOnly.ExecuteAsync(vm.Choices);
        Assert.StartsWith("Pair A: 1 items: This item is also on this PC",vm.ErrorMessage);
        Assert.All(host.Saves,s => Assert.True(s.Preview)); Assert.Empty(dialogs.Confirmations);
    }

    /// <summary>A confirmed Save that cannot fit the frame never reached the host.</summary>
    [Fact]
    public async Task An_oversized_confirm_shows_the_error_without_reloading_the_page()
    {
        var (vm,host,_) = await Open(); await Choose(vm,"Open in another app");
        host.Preview = _ => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync")],null));
        host.Confirm = _ => throw new System.IO.InvalidDataException();
        var prior = vm.Load;
        await vm.Exclude.ExecuteAsync(vm.Choices);
        Assert.Equal(("Too many items for one step. Select fewer.",prior,(string?)null),(vm.ErrorMessage,vm.Load,vm.ActionText));
    }

    [Fact]
    public async Task State_actions_are_offered_only_from_the_host_table()
    {
        var (vm, host, _) = await Open();
        NoticeTarget Row(string code,params string[] actions) => new("p","Pair A",new("x",code,"Text.",Actions:actions),false);
        Assert.False(vm.SyncAgain.CanExecute(Row("InfoAppearedOnPc"))); Assert.False(vm.KeepNotSynced.CanExecute(Row("InfoAppearedOnPc")));
        Assert.True(vm.SyncAgain.CanExecute(Row("InfoAppearedOnPc","syncAgain"))); Assert.True(vm.KeepNotSynced.CanExecute(Row("InfoAppearedOnPc","keepNotSynced")));
        Assert.False(vm.Exclude.CanExecute(Row(InUse,"retry","ignore"))); Assert.True(vm.Exclude.CanExecute(Row(InUse,"exclude")));
        Assert.False(vm.KeepDropboxOnly.CanExecute(Row("FailNameForbidden","ignore"))); Assert.True(vm.KeepDropboxOnly.CanExecute(Row("FailNameForbidden","keepDropboxOnly")));
        // Unfiltered, the set spans two reasons, so only an action both offer is offered; a filtered subset adds its own.
        Assert.False(vm.Exclude.CanExecute(vm.Choices)); Assert.False(vm.KeepDropboxOnly.CanExecute(vm.Choices)); Assert.True(vm.Ignore.CanExecute(vm.Choices)); Assert.False(vm.Retry.CanExecute(vm.Choices));
        await Choose(vm,"Open in another app");
        Assert.True(vm.Exclude.CanExecute(vm.Choices)); Assert.False(vm.KeepDropboxOnly.CanExecute(vm.Choices)); Assert.True(vm.Retry.CanExecute(vm.Choices));
        await Choose(vm,"Invalid name");
        Assert.False(vm.Exclude.CanExecute(vm.Choices)); Assert.True(vm.KeepDropboxOnly.CanExecute(vm.Choices));
        Assert.Empty(host.Saves);
    }

    [Fact]
    public async Task Row_saves_carry_the_notice_so_a_notice_cleared_while_the_box_is_open_changes_nothing()
    {
        var (vm, host, dialogs) = await Open();
        bool cleared = false, written = false;
        host.Preview = input => Reply(new Page<FolderStateOutcome>([.. input.Rows.Select(r => new FolderStateOutcome(r.Path,"synced","synced",false,"both","stopSync",null,null,"notKnown",["synced","both","pc","dropbox"],[]))],null));
        // The host's admission: a Confirm with the notice and its previewed outcome is refused once the notice is gone; one without them is an ordinary Save.
        host.Confirm = input => input.Rows.All(r => r.Notice == InUse && r.Outcome == "stopSync") && cleared
            ? Reply(new NoticeActionResult(new Dictionary<string,long> { ["changed"] = 1 },"changed")) : Done(written = true, input);
        dialogs.EditFolders = _ => cleared = true;
        await vm.Exclude.ExecuteAsync(new NoticeTarget("p","Pair A",new("a/1",InUse,"In use.",Actions:["retry","exclude","ignore"]),false));
        Assert.False(written); Assert.Contains("Changed since the preview",vm.ErrorMessage);
        Assert.All(host.Saves,s => Assert.Equal(InUse,Assert.Single(s.Rows).Notice));

        // Row Keep not synced is previewed first; cancelling its box sends no Confirm.
        host.Saves.Clear(); dialogs.ConfirmResult = false;
        await vm.KeepNotSynced.ExecuteAsync(new NoticeTarget("p","Pair A",new("d","InfoAppearedOnPc","Appeared.",Actions:["syncAgain","keepNotSynced"]),false));
        Assert.True(Assert.Single(host.Saves).Preview);
        Assert.Equal("Keep Not Synced",Assert.Single(dialogs.Confirmations).Title);
    }

    [Fact]
    public async Task A_search_narrows_the_set_preview_like_the_list()
    {
        var (vm, host, dialogs) = await Open();
        // Only the in-use rows match, so the set is that one reason without choosing it, and its preview names the search.
        vm.Search = "a/"; await vm.Load;
        Assert.True(vm.Exclude.CanExecute(vm.Choices));
        host.Preview = _ => Reply(new Page<FolderStateOutcome>([Outcome("a/1","stopSync")],null)); dialogs.ConfirmResult = false;
        await vm.Exclude.ExecuteAsync(vm.Choices);
        var preview = Assert.Single(host.Saves);
        Assert.Equal(("reason",InUse,"a/"),(preview.GroupBy,preview.Group,preview.Search)); Assert.Null(vm.ActionText);
    }

    /// <summary>An action that every reason of the set allows is offered: each reason of each pair is previewed, one question covers them, and each pair gets one Save.</summary>
    [Fact]
    public async Task A_set_of_several_reasons_and_pairs_is_asked_once_and_saved_once_for_each_pair()
    {
        const string locked = "FailLocalUnreadable";
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account"),TestHost.Pair("q","Pair B",@"C:\Other","/Other","account")]);
        inner.Items("p").Add((new("a",InUse,"In use.",Actions:["exclude","ignore"]),false)); inner.Items("p").Add((new("a/b",locked,"Locked.",Actions:["exclude","ignore"]),false));
        inner.Items("q").Add((new("c",InUse,"In use.",Actions:["exclude","ignore"]),false)); inner.Items("q").Add((new("d",locked,"Locked.",Actions:["exclude","ignore"]),false));
        var host = new SavingHost(inner); var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        Assert.True(vm.Exclude.CanExecute(vm.Choices)); Assert.False(vm.KeepDropboxOnly.CanExecute(vm.Choices));
        host.Preview = input => Reply(new Page<FolderStateOutcome>([(input.Id,input.Group) switch {
            ("p",InUse) => Outcome("a","stopSync"), ("p",_) => Outcome("a/b","stopSync"), ("q",InUse) => Outcome("c","stopSync"), _ => Outcome("d","changed") }],null));
        var saves = 0;
        // The settings file is refused once, on the second pair: what is left is previewed and asked again.
        host.Confirm = input => {
            if (input.Id == "q" && saves++ == 0) {
                host.Preview = again => Reply(new Page<FolderStateOutcome>(again.Id == "q" && again.Group == InUse ? [Outcome("c","stopSync")] : [],null));
                return new(ApiResult.Failed,Refusal:TextKey.SettingsSaveFailed);
            }
            return Done(true,input);
        };
        await vm.Exclude.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["Exclude 3 items","Exclude 1 items"],dialogs.Confirmations.Select(c => c.ConfirmText).Where(text => text.StartsWith("Exclude",StringComparison.Ordinal)));
        Assert.Contains("1 items: Changed since the preview",dialogs.Confirmations[0].Message);
        Assert.Equal([("p","a",InUse),("p","a/b",locked),("q","c",InUse),("q","c",InUse)],host.Saves.Where(s => !s.Preview).SelectMany(s => s.Rows.Select(r => (s.Id,r.Path,r.Notice!))));
        Assert.Equal(3,host.Saves.Count(s => !s.Preview)); Assert.Null(vm.ErrorMessage); Assert.StartsWith("Done: 3 items.",vm.ActionText);
    }

    /// <summary>A pair whose notices are gone before the question gets no line beside a pair that says why; with none left, one sentence says that they changed.</summary>
    [Theory, InlineData(true, "Pair B: 1 items: This item is also on this PC"), InlineData(false, "Changed since the preview. Nothing was done.")]
    public async Task A_pair_without_notices_left_gets_no_line(bool left, string shown)
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\A","/A","account"),TestHost.Pair("q","Pair B",@"C:\B","/B","account")]); var host = new SavingHost(inner);
        foreach (var id in new[] { "p", "q" }) inner.Items(id).Add((new(id,InUse,"In use.",Actions:["keepDropboxOnly"]),false));
        host.Preview = input => Reply(new Page<FolderStateOutcome>(left && input.Id == "q" ? [Outcome("q","onPc")] : [],null));
        var dialogs = new RecordingDialogService(); var vm = new NoticesViewModel(host,dialogs,new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        await vm.KeepDropboxOnly.ExecuteAsync(vm.Choices);
        Assert.Equal(["p","q"],host.Saves.Select(s => s.Id)); Assert.Empty(dialogs.Confirmations);
        Assert.StartsWith(shown,vm.ErrorMessage); Assert.DoesNotContain(Environment.NewLine,vm.ErrorMessage);
    }

    /// <summary>The preview and the Save name each pair's two folders as they were at the click, so a pair whose folders changed meanwhile refuses them.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_state_action_carries_the_folders_of_the_click(bool set)
    {
        global::SyncShark.Core.Contracts.RootIds Roots(int volume) => new(volume,"file","id:shown","ns");
        PairInfo Pair(string id,int volume) { var pair = TestHost.Pair(id,"Pair " + id,@"C:" + id,"/" + id,"account"); return pair with { Definition = pair.Definition with { Roots = Roots(volume) } }; }
        var state = new FakeHostState(); var inner = new ReleasedCommandHost([Pair("p",1),Pair("q",2)],state); var host = new SavingHost(inner);
        host.Preview = save => { state.Pairs["p"] = Pair("p",3); state.Pairs["q"] = Pair("q",4); return Reply(new Page<FolderStateOutcome>([Outcome(save.Id,"stopSync")],null)); };
        ItemInfo Notice(string name) => new(name,InUse,"In use.",Actions:["keepDropboxOnly"]);
        inner.Items("p").Add((Notice("p"),false)); inner.Items("q").Add((Notice("q"),false));
        var vm = new NoticesViewModel(host,new RecordingDialogService(),new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        await vm.KeepDropboxOnly.ExecuteAsync(set ? vm.Choices : new NoticeTarget("p","Pair p",Notice("p"),false));
        Assert.Equal(set ? [("p",true),("q",true),("p",false),("q",false)] : [("p",true),("p",false)],host.Saves.Select(s => (s.Id,s.Preview)));
        Assert.All(host.Saves,s => Assert.Equal(Roots(s.Id == "p" ? 1 : 2),s.ExpectedRoots));
    }

    /// <summary>Mixed Save results retain all reported outcomes.</summary>
    [Fact]
    public async Task A_confirmed_save_counts_each_refusal_without_retrying_the_plan()
    {
        var (vm,host,_) = await Open(); await Choose(vm,"Invalid name");
        host.Preview = _ => Reply(new Page<FolderStateOutcome>([Outcome("m","removePc"),Outcome("n","removePc")],null));
        host.Confirm = _ => Reply(NoticeActionResult.Of([NoticeActionResult.Changed,NoticeActionResult.OnPc]));
        await vm.KeepDropboxOnly.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Single(host.Saves,s => !s.Preview);
        Assert.Contains("1 items: Changed since the preview",vm.ActionText);
        Assert.Contains("1 failed: This item is also on this PC",vm.ActionText);
    }

    private static async Task<(NoticesViewModel, SavingHost, RecordingDialogService)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2" }) inner.Items("p").Add((new(name,InUse,"In use.",Actions:["retry","exclude","ignore"]),false));
        foreach (var name in new[] { "m", "n" }) inner.Items("p").Add((new(name,"FailNameForbidden","Name.",Actions:["keepDropboxOnly","ignore"]),false));
        var host = new SavingHost(inner); var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions());
        vm.SelectedPairId="p"; await vm.Load;
        return (vm, host, dialogs);
    }
    private static async Task Choose(NoticesViewModel vm,string label) { vm.Choices.Reasons.Single(c => c.Label.StartsWith(label,StringComparison.Ordinal)).Selected = true; await vm.Load; }
    private static FolderStateOutcome Outcome(string path,string outcome) => new(path,"synced","synced",false,"both",outcome,null,null,"notKnown",[],[]);
    private static ApiResult Reply(object value) => new(ApiResult.Ok,value);
    private static ApiResult Done(bool _,SetExclusion input) => Reply(new NoticeActionResult(new Dictionary<string,long> { ["done"] = input.Rows.Count },null));

    // Answers pair.setExclusion: the scripted preview, and a Confirm that counts every sent row done; records every Save.
    private sealed class SavingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public List<SetExclusion> Saves { get; } = [];
        public Func<SetExclusion,ApiResult> Preview { get; set; } = _ => new(ApiResult.Failed);
        public Func<SetExclusion,ApiResult> Confirm { get; set; } = input => Done(true,input);
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            if (input is not SetExclusion save) return Host.Call(method,input,ct);
            lock (Saves) Saves.Add(save);
            return Task.FromResult(save.Preview ? Preview(save) : Confirm(save));
        }
    }
}
