using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class FilesReadTests
{
    internal sealed class Source : IStructuredHost
    {
        internal List<(object Input,CancellationToken Token,Func<JsonElement,Task> Page)> Reads=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs=>[];
        internal Func<ItemThumbnails,CancellationToken,Task<Page<Thumbnail>>>? ThumbnailPage;
        internal FolderChild[]? Children;
        internal ApiResult? ChangesResult;
        internal AccountInfo[] Accounts=[];
        public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default)=>input is AccountList ? new ApiResult(ApiResult.Ok,Accounts) : input is ItemThumbnails p && ThumbnailPage!=null
            ? new ApiResult(ApiResult.Ok,await ThumbnailPage(p,ct)) : throw new InvalidOperationException();
        public async Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct){
            Reads.Add((input!,ct,output));
            if(input is FolderChildren folder){await output(Frame(Children??[new FolderChild(folder.Path.Length==0?"Root file":"Child",false)]));return new(ApiResult.Ok,new FolderCursor("one"));}
            if(input is ItemSearch)return new(ApiResult.Partial,Reason:"fixture");
            if(input is FolderChanges && ChangesResult is {} once){ChangesResult=null;return once;}
            if(Children==null && Reads.Count(r=>r.Input is FolderChanges)==1){await output(Frame(new FolderChild("Root file",false,Deleted:true),new FolderChild("Added",true)));return new(ApiResult.Ok,new FolderCursor("two"));}
            await Task.Delay(Timeout.Infinite,ct);throw new InvalidOperationException();
        }
        internal static JsonElement Frame(params FolderChild[] items)=>JsonSerializer.SerializeToElement(items,ApiWire.Json);
    }
    [Fact] public async Task Thumbnail_continuation_requests_only_undelivered_paths_and_keeps_order(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");string[] paths=["Parent/A.png","Parent/B.jpg","Parent/C.gif"];var requests=new List<string[]>();
        source.ThumbnailPage=(p,_)=>{requests.Add(p.Paths);return Task.FromResult<Page<Thumbnail>>(requests.Count switch {
            1=>new([new(paths[0],"AQ=="),new(paths[1],null)],"2"),2=>new([new(paths[2],"Aw==")],null),_=>throw new InvalidOperationException()});};
        var output=await vm.Thumbnails(paths,global::SyncShark.Core.Contracts.FileThumbnail.List,default);
        Assert.Collection(requests,first=>Assert.Equal(paths,first),second=>Assert.Equal(new[]{paths[2]},second));
        Assert.Equal(new Thumbnail[]{new(paths[0],"AQ=="),new(paths[1],null),new(paths[2],"Aw==")},output);
    }
    [Fact] public async Task Hiding_resumes_the_cursor_and_a_late_folder_frame_cannot_replace_search_results(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);Assert.Equal("Added",Assert.Single(vm.Rows).Name);var open=source.Reads.Last();Assert.Equal("two",Assert.IsType<FolderChanges>(open.Input).Cursor);
        vm.SetVisible(false);Assert.True(open.Token.IsCancellationRequested);vm.SetVisible(true);Assert.Equal("two",Assert.IsType<FolderChanges>(source.Reads.Last().Input).Cursor);
        Assert.Single(source.Reads,r=>r.Input is FolderChildren);vm.Search="needle";Assert.DoesNotContain(source.Reads,r=>r.Input is ItemSearch);
        await vm.SubmitSearch.ExecuteAsync();await open.Page(Source.Frame(new("Late",false),new("Stale",false)));Assert.Empty(vm.Rows);Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Format("FilesPartialSearch","fixture"),vm.ErrorMessage);Assert.IsType<ItemSearch>(source.Reads.Last().Input);
        vm.SetVisible(false);
    }
    [Fact] public void A_listed_row_whose_name_is_not_one_folder_level_is_not_shown(){
        var source=new Source{Children=[new("Kept",false),new("Other/Nested",false)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);
        Assert.Equal("Kept",Assert.Single(vm.Rows).Name);
        vm.SetVisible(false);
    }
    [Theory, InlineData(ApiResult.Failed,1), InlineData(ApiResult.Stale,2)]
    public void A_failed_change_read_keeps_the_rows_and_only_a_reset_lists_again(string status,int listings){
        var source=new Source{Children=[new("Kept",false)],ChangesResult=new(status,Reason:"fixture")};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);
        Assert.Equal(listings,source.Reads.Count(r=>r.Input is FolderChildren));Assert.Equal("Kept",Assert.Single(vm.Rows).Name);
        Assert.Equal(status==ApiResult.Failed,vm.ErrorMessage!=null);
        vm.SetVisible(false);
    }
}
