using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class FilesTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(2000)]
    [InlineData(100000)]
    public void Full_pages_merge_once_and_one_delta_changes_only_its_target(int count)
    {
        const int pageSize=2000; // Dropbox list_folder maximum.
        var rows=new FilesRows();var clock=System.Diagnostics.Stopwatch.StartNew();long initial=GC.GetAllocatedBytesForCurrentThread();int pages=0;
        for(int end=count;end>0;end-=pageSize){rows.Merge(Enumerable.Range(end-pageSize,pageSize).Select(i=>new FilesRow(new(i.ToString("D6"),false,i),"Parent")));pages++;}
        var listed=clock.Elapsed;var allocated=GC.GetAllocatedBytesForCurrentThread()-initial;
        Assert.Equal(count,rows.Items.Count);var keep=rows.Items[^1];var first=rows.Items[0];
        rows.Change(new(new(first.Name,false,Deleted:true),"Parent"));Assert.Same(keep,rows.Items[^1]);Assert.Equal(count-1,rows.Items.Count);
        output.WriteLine($"rows={count} pages={pages} list_ms={listed.TotalMilliseconds:F1} allocated_bytes={allocated} delta_ms={(clock.Elapsed-listed).TotalMilliseconds:F1}");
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
        await vm.Back.ExecuteAsync();Assert.Equal(root,vm.Current);vm.Open(new(new("A #.txt",false),"Parent Folder"));Assert.EndsWith("/Parent%20Folder?preview=A%20%23.txt",actions.OpenedDropboxFolders.Single());
        vm.Scope(root.Account);Assert.False(vm.Forward.CanExecute(null));Assert.False(vm.Back.CanExecute(null));vm.SetVisible(false);
    }
}
