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

    private sealed class SelectionHost(global::SyncShark.Core.Contracts.PairDef pair,string local,string remote,string sibling) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        public List<PairUpdate> Updates {get;}=[];
        public List<FolderChildren> Reads {get;}=[];
        public List<SetExclusion> Writes {get;}=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs {get;}=[new(pair,false,null,null,null)];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default,Action<string>? progress=null) {
            if(method=="pair.update" && input is PairUpdate update) { Updates.Add(update); return Task.FromResult(new ApiResult("ok")); }
            if(method=="folder.children" && input is FolderChildren read) {
                Reads.Add(read); FolderChild[] entries=read.Side=="local" ? [new("C",false)] : [new("A",true),new("B",true),new("c",false)];
                return Task.FromResult(new ApiResult(read.Side=="local"?local:remote,entries));
            }
            if(method=="pair.setExclusion" && input is SetExclusion write) { Writes.Add(write); return Task.FromResult(new ApiResult(write.Path=="Parent/B"?sibling:"ok")); }
            throw new InvalidOperationException(method);
        }
    }
}
