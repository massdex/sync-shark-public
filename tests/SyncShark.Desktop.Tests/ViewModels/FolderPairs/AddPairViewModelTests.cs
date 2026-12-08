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
        Assert.Equal(FirstSyncRule.NewestWins, viewModel.SelectedFirstSync.Rule);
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

    [Theory]
    [InlineData("ok", "ok", "ok", true)]
    [InlineData("partial", "ok", "ok", false)]
    [InlineData("ok", "unrepresentable", "ok", false)]
    [InlineData("ok", "ok", "failed", false)]
    [InlineData("ok", "ok", "unknown", false)]
    public async Task Partial_selection_protects_both_sides_before_removing_parent(string local,string remote,string sibling,bool applied)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new(global::SyncShark.Core.Contracts.Side.Remote,"Parent")]}};
        var host=new SelectionHost(pair,local,remote,sibling); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await vm.SetIncluded(pair,"remote","Parent/A",true);
        Assert.Equal(new[]{"local","remote"},host.Reads.Select(r=>r.Side));
        Assert.All(host.Reads,r=>{Assert.Equal(pair.Id,r.Pair);Assert.Equal("Parent",r.Path);});
        if(local!="ok" || remote!="ok") { Assert.Empty(host.Writes); return; }
        Assert.Equal(new[]{"Parent/C","Parent/B"},host.Writes.Where(w=>w.Excluded).Select(w=>w.Path));
        Assert.Equal(applied,host.Writes.Any(w=>!w.Excluded));
        if(applied) Assert.Equal(new SetExclusion(pair.Id,"remote","Parent",false),host.Writes.Last());
        else Assert.Contains(Massdex.SyncShark.Desktop.ViewModels.HostOutcomeText.Display(new ApiResult(sibling)),vm.Output);
    }

    [Fact]
    public async Task Save_sends_only_the_rule_delta_and_discard_sends_nothing()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var host=new SelectionHost(pair,"ok","ok","ok"); var external=new RecordingExternalActions();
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
        var host=new SelectionHost(pair,"ok","ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        var root=vm.RemoteTree.Single(); var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        root.Expanded=true; Assert.Null(Assert.Single(root.Nodes)); Assert.True(root.Load.IsExecuting);
        pending.SetResult(new ApiResult(ApiResult.Partial)); await Task.Yield();
        Assert.True(root.Expanded); Assert.True(root.HasError); Assert.Same(root,vm.RemoteTree.Single()); Assert.Equal(pair.Id,vm.Selected!.Definition.Id);
        pending=new(); var retry=root.Load.ExecuteAsync(); Assert.True(root.Load.IsExecuting); pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("x.txt",false)})); await retry;
        var file=Assert.Single(root.Nodes); Assert.Equal("x.txt",file!.FileName); Assert.False(root.HasError);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("bad/name",false)})); await root.Load.ExecuteAsync();
        Assert.True(root.HasError); Assert.Same(file,Assert.Single(root.Nodes)); Assert.All(host.Reads,r=>Assert.Equal(new FolderChildren(pair.Id,"remote",""),r)); Assert.Empty(host.Writes);
    }

    [Fact]
    public async Task Rule_rows_remove_only_the_recorded_side_and_edit_ignore_draft()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new(global::SyncShark.Core.Contracts.Side.Local,"dir"),new(global::SyncShark.Core.Contracts.Side.Local,"DIR"),new(global::SyncShark.Core.Contracts.Side.Remote,"dir")]}};
        var host=new SelectionHost(pair,"ok","ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        Assert.Equal(new[]{"dir","dir"},vm.ExcludedPaths.Select(row=>row.Title)); Assert.Equal(3,pair.Rules.Exclusions.Count);
        await vm.ExcludedPaths.Last().PrimaryCommand.ExecuteAsync(); Assert.Equal(new SetExclusion(pair.Id,"remote","dir",false),Assert.Single(host.Writes));
        vm.RuleInput="FileName:test"; await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows); Assert.Empty(host.Updates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pair_tree_groups_by_kind_and_sorts_numbers_like_Explorer(bool local)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var host=new SelectionHost(pair,"ok","ok","ok"); var external=new RecordingExternalActions();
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

    private sealed class SelectionHost(global::SyncShark.Core.Contracts.PairDef pair,string local,string remote,string sibling) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        public Func<Task<ApiResult>>? ChildReply;
        public List<PairUpdate> Updates {get;}=[];
        public List<FolderChildren> Reads {get;}=[];
        public List<SetExclusion> Writes {get;}=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs {get;}=[new(pair,false,null,null,null)];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(method=="pair.update" && input is PairUpdate update) { Updates.Add(update); return Task.FromResult(new ApiResult("ok")); }
            if(method=="folder.children" && input is FolderChildren read) {
                Reads.Add(read); if(ChildReply!=null) return ChildReply(); FolderChild[] entries=read.Side=="local" ? [new("C",false)] : [new("A",true),new("B",true),new("c",false)];
                return Task.FromResult(new ApiResult(read.Side=="local"?local:remote,entries));
            }
            if(method=="pair.setExclusion" && input is SetExclusion write) { Writes.Add(write); return Task.FromResult(new ApiResult(write.Path=="Parent/B"?sibling:"ok")); }
            throw new InvalidOperationException(method);
        }
    }
}
