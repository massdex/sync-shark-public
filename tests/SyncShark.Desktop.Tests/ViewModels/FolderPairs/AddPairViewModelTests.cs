using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Add pair against the fake host: accounts, creation, refusals and the lost reply.</summary>
public sealed class AddPairViewModelTests
{
    [Fact]
    public async Task Load_lists_only_distinct_accounts_referenced_by_pairs()
    {
        var host = ReleasedCommandHost.Sample();
        var viewModel = new AddPairViewModel(host, new RecordingDialogService());

        await viewModel.Load();

        Assert.True(viewModel.HasAccounts);
        Assert.Equal(2, viewModel.Accounts.Count);
        Assert.Contains(viewModel.AccountOptions, o => o.Key == TestHost.WorkAccountId && o.Value == "Work account");
        Assert.NotNull(viewModel.SelectedAccount);
        Assert.Equal(FirstSyncRule.NewestWins, viewModel.Choices.Differs.Rule);
    }



    [Fact]
    public async Task Invalid_fields_show_feedback_without_sending_or_closing()
    {
        var host = ReleasedCommandHost.Sample();
        var viewModel = new AddPairViewModel(host, new RecordingDialogService())
        {
            NameText = string.Empty,
            LocalRoot = @"C:\Sample\New",
            DropboxPath = "/New",
        };
        await viewModel.Load();
        var closed = false;
        viewModel.CloseRequested += () => closed = true;

        var sends = host.Sends;
        viewModel.CreateCommand.Execute(null);
        Assert.Equal(sends, host.Sends);

        Assert.False(viewModel.Created);
        Assert.False(closed);
        Assert.True(viewModel.HasRefusal);
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("InvalidPairFields"), viewModel.RefusalMessage);
    }


    [Fact]
    public async Task An_unavailable_host_is_reported_when_accounts_are_read()
    {
        var host = ReleasedCommandHost.Sample();
        host.Present = false;
        var viewModel = new AddPairViewModel(host, new RecordingDialogService());

        await viewModel.Load();

        Assert.True(viewModel.HasAccountsError);
        Assert.Equal(FakeHostText.HostCannotServe, viewModel.AccountsError);
        Assert.False(viewModel.HasAccounts);
    }

    [Fact]
    public void Browse_uses_the_folder_picker_answer()
    {
        var host = ReleasedCommandHost.Sample();
        var dialogs = new RecordingDialogService { FolderToPick = @"C:\Sample\Chosen" };
        var viewModel = new AddPairViewModel(host, dialogs);

        viewModel.BrowseLocalCommand.Execute(null);

        Assert.Equal(@"C:\Sample\Chosen", viewModel.LocalRoot);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Including_child_stages_only_its_path_and_confirm_sends_one_batch(bool confirm)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Parent")]}};
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService {ConfirmResult=confirm},external,new(host,external));
        await vm.SetIncluded(pair,"local","Parent/A",true);
        await vm.SetIncluded(pair,"remote","Parent/A",true);
        Assert.Empty(host.Reads); Assert.Empty(host.Batches); await vm.Save.ExecuteAsync();
        Assert.True(host.Batches[0].Preview); Assert.Equal(confirm?2:1,host.Batches.Count);
        var row=Assert.Single(host.Batches.Last().Rows); Assert.Equal("Parent/A",row.Path); Assert.Equal("synced",row.State);
        Assert.Equal("newest",row.Differs); Assert.Equal(FolderStateChange.Respect,row.OneSide); Assert.Equal(!confirm,host.Batches.Last().Preview);
    }

    [Theory, InlineData(ApiResult.Refused), InlineData(ApiResult.Failed)]
    public async Task Pc_only_save_failure_shows_the_requirement_and_host_reason_and_keeps_the_draft(string status)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        const string reason="Could not read Photos/example.txt on this PC. Access denied.";
        var host=new SelectionHost(pair,"ok","ok") {SaveReply=new(status,Reason:reason)}; var external=new RecordingExternalActions();
        var editor=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await editor.SetIncluded(pair,"local","Photos",false); await editor.Save.ExecuteAsync();
        Assert.Contains("all its files must be available on this PC",editor.Output); Assert.Contains(reason,editor.Output);
        Assert.Empty(editor.Selected!.Definition.Rules.Exclusions); Assert.False(editor.Tick(pair,"Photos","local"));
        Assert.Collection(host.Batches,b=>Assert.True(b.Preview),b=>{Assert.False(b.Preview);Assert.Equal(FolderStateChange.PcOnly,Assert.Single(b.Rows).State);});
    }

    [Fact]
    public async Task Save_sends_only_the_rule_delta_and_discard_sends_nothing()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        vm.Draft="FileName:keep"; await vm.Discard.ExecuteAsync(); Assert.Empty(host.Updates);
        vm.Draft="FileName:keep"; await vm.Save.ExecuteAsync();
        vm.Draft=""; await vm.Save.ExecuteAsync();
        Assert.Equal(new[]{true,false},host.Updates.Select(u=>u.IgnoreRuleDelta!.Added));
        Assert.All(host.Updates,u=>{ Assert.Null(u.Ignores); Assert.Equal("keep",u.IgnoreRuleDelta!.Rule.Value); Assert.Equal(pair.Id,u.Id); });
    }

    [Fact]
    public async Task Expanded_branch_keeps_children_and_retries_its_own_read()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        var root=vm.RemoteTree.Single(); var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        root.Expanded=true; Assert.Null(Assert.Single(root.Nodes)); Assert.True(root.Load.IsExecuting);
        pending.SetResult(new ApiResult(ApiResult.Partial)); await Task.Yield();
        Assert.True(root.Expanded); Assert.True(root.HasError); Assert.Same(root,vm.RemoteTree.Single()); Assert.Equal(pair.Id,vm.Selected!.Definition.Id);
        pending=new(); var retry=root.Load.ExecuteAsync(); Assert.True(root.Load.IsExecuting); pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("x.txt",false)})); await retry;
        var file=Assert.Single(root.Nodes); Assert.Equal("x.txt",file!.FileName); Assert.False(root.HasError);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("bad/name",false)})); await root.Load.ExecuteAsync();
        Assert.True(root.HasError); Assert.Same(file,Assert.Single(root.Nodes)); Assert.All(host.Reads,r=>Assert.Equal(new FolderChildren(pair.Id,"remote",""),r)); Assert.Empty(host.Batches);
    }

    [Fact]
    public async Task Duplicate_stored_paths_stage_one_rejoin_and_leave_ignore_rules_independent()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("dir"),new("DIR")]}};
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await vm.LoadExclusions(); await Assert.Single(vm.ExcludedPaths).PrimaryCommand.ExecuteAsync(); Assert.Empty(host.Batches);
        await vm.Discard.ExecuteAsync(); await vm.Save.ExecuteAsync(); Assert.Empty(host.Batches);
        vm.RuleInput="FileName:test"; await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows); Assert.Empty(host.Updates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pair_tree_groups_by_kind_and_sorts_numbers_like_Explorer(bool local)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        var root=(local?vm.LocalTree:vm.RemoteTree).Single(); var pending=new TaskCompletionSource<ApiResult>();host.ChildReply=()=>pending.Task;
        var loading=root.Load.ExecuteAsync(); Assert.True(root.Loading);
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("File 10",false),new("Set 10",true),new("File 2",false),new("Set 2",true)}));
        await loading;Assert.False(root.Loading);
        Assert.Equal(new[]{"Set 2","Set 10","File 2","File 10"},root.Nodes.Select(n=>n!.Name));
        Assert.Equal(new[]{"Set 2","Set 10"},root.Folders.Select(n=>n!.Name));
    }

    [Fact]
    public void Dropbox_picker_searches_folder_descendants_and_restores_the_root_when_cleared()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions();
        using var shell=new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),external,host);
        using var browser=shell.PairsPage.Browser()!; var root=browser.Roots.Single();browser.Search="Documents";
        Assert.Equal("Documents",Assert.Single(browser.Roots).RelativePath);
        browser.Search="missing";Assert.Empty(browser.Roots);Assert.NotNull(browser.Empty);
        browser.Search="";Assert.Same(root,browser.Roots.Single());Assert.True(root.Expanded);
    }

    [Fact]
    public async Task Shared_editor_browses_the_selected_account_without_an_existing_pair() {
        var host=new ReleasedCommandHost([]); var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService();
        var page=new PairsViewModel(host,dialogs,external,new(host,external)); await page.Add.ExecuteAsync();
        var add=Assert.IsType<AddPairViewModel>(page.Creation); Assert.False(add.HasAccounts); Assert.Null(page.Browser());
        await add.ConnectAccount.ExecuteAsync(); Assert.True(add.HasAccounts); Assert.Same(add.Choices,page.EditorChoices);
        using var browser=page.Browser()!; Assert.Equal(add.SelectedAccount,browser.AccountId); Assert.Equal("/",browser.Location);
        var root=Assert.Single(browser.Roots); await root.Load.ExecuteAsync(); Assert.False(root.HasError);
        page.ChooseRemote(browser,root); Assert.Equal("/",add.DropboxPath);
        var folder=root.Folders.First()!; page.ChooseRemote(browser,folder); Assert.Equal("/"+folder.Name,add.DropboxPath);
        await add.ConnectAccount.ExecuteAsync(); Assert.Empty(add.DropboxPath); page.ChooseRemote(browser,folder); Assert.Empty(add.DropboxPath);
        Assert.Empty(host.Pairs);
    }
    private sealed class SelectionHost(global::SyncShark.Core.Contracts.PairDef pair,string local,string remote) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        public ApiResult? SaveReply { get; init; }
        public Func<Task<ApiResult>>? ChildReply;
        public List<PairUpdate> Updates {get;}=[];
        public List<FolderChildren> Reads {get;}=[];
        public List<SetExclusion> Batches {get;}=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs {get;}=[new(pair,false,null,null,null)];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is SetExclusion batch) { Batches.Add(batch); if(!batch.Preview && SaveReply!=null) return Task.FromResult(SaveReply); return Task.FromResult(new ApiResult(ApiResult.Ok,new FolderStates(batch.Rows.Select(r=>new FolderStateOutcome(r.Path,"both","both",false,r.State!,"syncAgain",3,512,"lastKnown",["synced","both","pc","dropbox"],[])).ToArray(),pair.Rules))); }
            if(method=="pair.update" && input is PairUpdate update) { Updates.Add(update); return Task.FromResult(new ApiResult("ok")); }
            if(method=="folder.children" && input is FolderChildren read) {
                Reads.Add(read); if(ChildReply!=null) return ChildReply(); FolderChild[] entries=read.Side=="local" ? [new("C",false)] : [new("A",true),new("B",true),new("c",false)];
                return Task.FromResult(new ApiResult(read.Side=="local"?local:remote,entries));
            }
            throw new InvalidOperationException(method);
        }
    }
}
