using Massdex.SyncShark.Desktop.ViewModels.Files;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class FilesTests
{
    /// <summary>Files has no provider path into Drive, even when it is the only connection.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Files_lists_only_file_accounts(bool mixed)
    {
        var host = new DriveFolderPickerTests.Source();
        if (!mixed) host.Accounts = [DriveFolderPickerTests.Drive("one")];
        var actions = new RecordingExternalActions(); var accounts = new ConnectionsViewModel(host, actions);
        await accounts.LoadAccounts(); var files = new FilesViewModel(host, accounts, actions, () => { }, () => { });
        files.SetVisible(true);
        Assert.Equal(!mixed, files.NeedsConnection);
        if (mixed) Assert.Equal("files", Assert.Single(files.Rows).Account); else Assert.Empty(files.Rows);
        Assert.Empty(host.Reads); files.SetVisible(false);
    }

    private sealed class FolderHost() : ForwardingHost(TestHost.CreateHost().Commands)
    {
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default)
        {
            Assert.Equal(new CreateFolder("account","Parent","Child"),Assert.IsType<CreateFolder>(input));
            return Task.FromResult(new ApiResult(ApiResult.Unknown,Refusal:global::SyncShark.Core.Contracts.TextKey.RequestFailed));
        }
    }

    /// <summary>An uncertain create keeps the host's warning and the entered name.</summary>
    [Fact]
    public async Task Files_keeps_the_host_refusal_text_and_entered_name_when_new_folder_fails()
    {
        var host = new FolderHost();
        var actions = new RecordingExternalActions();
        var vm = new FilesViewModel(host,new ConnectionsViewModel(host,actions),actions,()=>{},()=>{});
        vm.Visit(new("account","Parent"));
        vm.ChildName = "Child";
        await vm.NewFolder.ExecuteAsync();
        Assert.Equal("Sync Shark could not do that. Check whether it took effect before trying again.",vm.ErrorMessage);
        Assert.Equal("Child",vm.ChildName);
    }

    /// <summary>Each press that goes to another place, and Show Deleted, leaves one line in the log that names the press and no folder. What the page
    /// does by itself leaves none, and neither does a press that stays where it is.</summary>
    [Fact]
    public async Task A_move_and_Show_Deleted_leave_one_line_each_without_a_path()
    {
        var source=new FilesReadTests.Source();var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        using var log=new FailureLog();
        vm.Visit(new("account","Private/Inner"));
        await vm.Go.ExecuteAsync(vm.Current);
        await vm.Go.ExecuteAsync(new Location("account","Private"));
        vm.Open(new(new("Inner",true),"Private"));
        vm.Up();
        await vm.Back.ExecuteAsync();
        await vm.Forward.ExecuteAsync();
        vm.Search="Private";await vm.SubmitSearch.ExecuteAsync();
        vm.Selection([new(new("found.txt",false),"Private/Elsewhere")]);
        await vm.DetailFields.Single(f=>f.Label==ClientText.Get(ClientKey.FilesLocation)).Command!.ExecuteAsync();
        Assert.Equal("Private/Elsewhere",vm.Current.Path);
        vm.ShowDeleted=true;await vm.ClearFilters.ExecuteAsync();await vm.ClearFilters.ExecuteAsync();
        vm.Scope("account");
        var lines=log.Lines();
        Assert.Equal(["Go ","FilesRow ","FilesAncestors ","FilesBack ","FilesForward ","FilesLocation ","FilesShowDeleted True","FilesShowDeleted False"],
            lines.Select(l=>l.Split('\t')).Where(f=>f[2]==LogFiles.Navigate).Select(f=>f[3]+" "+f[4]));
        Assert.DoesNotContain(lines,l=>l.Contains("Private")||l.Contains("Inner"));
    }

    /// <summary>Retry, F5, Preview and Versions leave one line each; what the page reads by itself leaves none.</summary>
    [Fact]
    public async Task A_press_that_only_reads_leaves_one_line()
    {
        var refused=new ApiResult(ApiResult.Failed);
        var source=new FilesReadTests.Source{Preview=(_,_)=>Task.FromResult(refused),Reply=_=>refused};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        await FailureLog.Presses(()=>{vm.SetVisible(true);vm.AccountsChanged();vm.Scope("account");});
        await FailureLog.Presses(()=>vm.Retry.ExecuteAsync(),nameof(ClientKey.Retry));
        await FailureLog.Presses(vm.Reload,nameof(ClientKey.Refresh));
        vm.Search="Child";await vm.SubmitSearch.ExecuteAsync();
        await FailureLog.Presses(vm.ShowChanges);
        vm.Selection([new(new("A.pdf",false,Preview:true),"")]);
        await FailureLog.Presses(()=>vm.Preview.ExecuteAsync(),nameof(ClientKey.FilesPreview));
        await FailureLog.Presses(()=>vm.RowActions.Single(a=>a.Label==ClientText.Get(ClientKey.FilesVersions)).Command.ExecuteAsync(),nameof(ClientKey.FilesVersions));
        vm.SetVisible(false);
    }

    /// <summary>An account opened by its row and All Accounts in the path are the choice of an account; the way up is not. Under the header's account
    /// the header makes the choice, and its own line.</summary>
    [Fact]
    public async Task An_account_opened_in_Files_and_All_Accounts_leave_the_word_Account()
    {
        var source=new FilesReadTests.Source();var actions=new RecordingExternalActions();int cleared=0;
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>cleared++);
        using var log=new FailureLog();
        var account=new FilesRow(new("Personal",true),"",new("account",null,0));
        vm.Open(account);await vm.Go.ExecuteAsync(vm.AccountsRoot);await vm.Go.ExecuteAsync(vm.AccountsRoot);
        vm.Open(account);vm.Up();
        vm.Scope("account");await vm.Go.ExecuteAsync(vm.AccountsRoot);
        Assert.Equal(1,cleared);
        Assert.Equal(["Account ","Account ","Account ","FilesAncestors "],
            log.Lines().Select(l=>l.Split('\t')).Where(f=>f[2]==LogFiles.Navigate).Select(f=>f[3]+" "+f[4]));
    }

    /// <summary>Two and four interleaved pages, a repeated frame, a changed selection and a retry.</summary>
    [Theory, InlineData(2), InlineData(4)]
    public async Task Full_pages_merge_once_and_one_delta_changes_only_its_target(int pages)
    {
        FolderChild[] Page(int n)=>[new($"B{n}",false,n),new($"A{n}",false,n)];
        var source=new FilesReadTests.Source {Children=Page(0),Listing=Enumerable.Range(0,pages).Select(Page).Append(Page(0))};
        var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");
        int publications=0;
        IReadOnlyList<FilesRow>? first=null;
        vm.PropertyChanged+=(_,e)=>{
            if(e.PropertyName!=nameof(vm.Rows))return;
            if(++publications==1){first=vm.Rows;first[0].Selected=true;}
        };
        vm.SetVisible(true);
        var rows=vm.Rows;
        Assert.Same(first,rows);
        Assert.Equal(pages,publications);
        var expected=Enumerable.Range(0,pages).SelectMany(Page).Select(x=>x.Name).Order(StringComparer.Ordinal);
        Assert.Equal(expected,rows.Select(x=>x.Name));
        var selected=Assert.Single(rows,x=>x.Selected);
        Assert.Equal("A0",selected.Name);
        var keep=rows[^1];
        var change=source.Reads.Last().Page;
        await change(FilesReadTests.Source.Frame(selected.Item with {Size=pages}));
        Assert.Equal((long?)pages,Assert.Single(rows,x=>x.Selected).Item.Size);
        await change(FilesReadTests.Source.Frame(selected.Item with {Deleted=true}));
        Assert.Same(keep,rows[^1]);
        Assert.Equal(pages*source.Children.Length-1,rows.Count);
        source.Listing=null;
        await vm.Retry.ExecuteAsync();
        Assert.Equal(2,source.Reads.Count(x=>x.Input is FolderChildren));
        Assert.Equal(source.Children.Length,vm.Rows.Count);
        Assert.Equal(pages+3,publications); // change, deletion, fresh listing
        vm.SetVisible(false);
    }
    [Fact] public void Sorted_pages_and_delta_keep_folders_first_and_unknown_values_last(){
        var rows=new FilesRows();FilesRow Row(string name,bool folder,long? size=null)=>new(new(name,folder,size),"Parent");
        rows.Merge([Row("Large",false,12),Row("Folder",true)]);rows.Merge([Row("Unknown",false),Row("Small",false,1)]);rows.Order(nameof(FilesRow.Size),true);
        Assert.Equal(new[]{"Folder","Large","Small","Unknown"},rows.Items.Select(r=>r.Name));
        rows.Items[1].Selected=true;rows.Change(Row("Large",false,0));Assert.True(rows.Items[2].Selected);
        rows.Change(new(new("Small",false,Deleted:true),"Parent"));Assert.Equal(new[]{"Folder","Large","Unknown"},rows.Items.Select(r=>r.Name));
    }
    [Fact] public async Task Back_from_search_preserves_sort_but_clear_resets_both(){
        var source=new FilesReadTests.Source();var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Visit(new("account","Parent/Child"));Assert.Equal(new[]{"account","Parent","Child"},vm.Crumbs.Select(c=>c.Title));
        vm.SortKey=nameof(FilesRow.Size);vm.Descending=true;vm.Search="sample";await vm.SubmitSearch.ExecuteAsync();
        await vm.Back.ExecuteAsync();Assert.False(vm.Searching);Assert.True(vm.FilterActive);Assert.True(vm.Descending);
        vm.Search="sample";await vm.SubmitSearch.ExecuteAsync();await vm.ClearFilters.ExecuteAsync();
        Assert.False(vm.FilterActive);Assert.False(vm.Descending);Assert.Equal(nameof(FilesRow.Name),vm.SortKey);Assert.Empty(vm.Search);
        await vm.Go.ExecuteAsync(vm.AccountsRoot);Assert.True(vm.All);
    }
    [Fact] public async Task Picker_change_resets_history_and_search_and_online_escapes_each_part(){
        var host=TestHost.CreateHost().Commands;var actions=new RecordingExternalActions();var accounts=new ConnectionsViewModel(host,actions);await accounts.LoadAccounts();
        var vm=new FilesViewModel(host,accounts,actions,()=>{},()=>{});vm.SetVisible(true);vm.Open(vm.Rows.First());var root=vm.Current;Assert.False(vm.All);vm.Visit(root with{Path="Parent"});
        vm.Search="Child";await vm.SubmitSearch.ExecuteAsync();Assert.True(vm.Searching);await vm.Back.ExecuteAsync();Assert.False(vm.Searching);Assert.Equal("Parent",vm.Current.Path);
        await vm.Back.ExecuteAsync();Assert.Equal(root,vm.Current);vm.Open(new(new("A #.txt",false),"Parent Folder"));Assert.EndsWith("/Parent%20Folder?preview=A%20%23.txt",actions.OpenedLinks.Single());
        vm.Scope(root.Account);Assert.False(vm.Forward.CanExecute(null));Assert.False(vm.Back.CanExecute(null));vm.SetVisible(false);
    }
}
