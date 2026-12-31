using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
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
        internal Task<ApiResult>? ThumbnailTerminal;
        internal Func<IFileSelection,Func<JsonElement,Task>,Task<ApiResult>>? Action;
        internal Func<ItemPreview,Func<JsonElement,Task>,Task<ApiResult>>? Preview;
        internal Func<Func<JsonElement,Task>,Task<ApiResult>>? Search;
        internal FolderChild[]? Children;
        internal IEnumerable<FolderChild[]>? Listing;
        internal ApiResult? ChangesResult;
        internal AccountInfo[] Accounts=[];
        internal Func<object,ApiResult>? Reply;
        internal Func<CreateFolder, Task<ApiResult>>? Create;
        public Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => input switch
        {
            AccountList => Task.FromResult(new ApiResult(ApiResult.Ok, Accounts)),
            CreateFolder folder when Create != null && method == HostMethods.For<CreateFolder>() => Create(folder),
            _ => Task.FromResult((Reply ?? throw new InvalidOperationException())(input!)),
        };
        public async Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct){
            Reads.Add((input!,ct,output));
            if(input is ItemThumbnails batch){
                Assert.Equal(HostMethods.For<ItemThumbnails>(),method);
                if(ThumbnailPage!=null)
                    foreach(var row in (await ThumbnailPage(batch,ct)).Items)await output(JsonSerializer.SerializeToElement(row,ApiWire.Json));
                return ThumbnailTerminal==null?new(ApiResult.Ok):await ThumbnailTerminal;
            }
            if(input is ItemPreview preview && Preview!=null)return await Preview(preview,output);
            if(input is IFileSelection job && Action!=null)return await Action(job,output);
            if(input is FolderChildren folder){
                foreach(var page in Listing??[Children??[new FolderChild(folder.Path.Length==0?"Root file":"Child",false)]])await output(Frame(page));
                return new(ApiResult.Ok,new FolderCursor("one"));
            }
            if(input is ItemSearch)return Search!=null?await Search(output):new(ApiResult.Partial,Reason:"fixture");
            if(input is FolderChanges && ChangesResult is {} once){ChangesResult=null;return once;}
            if(Children==null && Reads.Count(r=>r.Input is FolderChanges)==1){await output(Frame(new FolderChild("Root file",false,Deleted:true),new FolderChild("Added",true)));return new(ApiResult.Ok,new FolderCursor("two"));}
            await Task.Delay(Timeout.Infinite,ct);throw new InvalidOperationException();
        }
        internal static JsonElement Frame(params FolderChild[] items)=>JsonSerializer.SerializeToElement(items,ApiWire.Json);
    }
    /// <summary>Shared images need one request per distinct path and remain provisional until success.</summary>
    [Fact] public async Task Thumbnails_share_one_batch_and_wait_for_success(){
        var terminal=new TaskCompletionSource<ApiResult>();
        Thumbnail[] rows=[new("Parent/A.png","AQ=="),new("Parent/a.png",null),new("Parent/B.jpg","Aw==")];
        var source=new Source{ThumbnailPage=(_,_)=>Task.FromResult(new Page<Thumbnail>(rows,null)),ThumbnailTerminal=terminal.Task};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");string[] paths=[rows[0].Path,rows[1].Path,rows[0].Path,rows[2].Path];
        var read=vm.Thumbnails(paths,ThumbnailSize.List,default);
        Assert.False(read.IsCompleted);
        terminal.SetResult(new(ApiResult.Ok));
        var result=await read;
        var batch=Assert.IsType<ItemThumbnails>(Assert.Single(source.Reads).Input);
        Assert.Equal("account",batch.Account);Assert.Equal(ThumbnailSize.List,batch.Size);
        Assert.Equal(rows.Select(r=>r.Path),batch.Paths);Assert.Equal(rows,result.Values);
        Assert.Equal(new string?[]{"AQ==",null,"AQ==","Aw=="},paths.Select(path=>result[path].Jpeg));
    }
    /// <summary>A refused, lost or cancelled terminal discards even valid output without fetching again.</summary>
    [Theory, InlineData(ApiResult.Failed), InlineData(ApiResult.Unknown), InlineData(ApiResult.Ok)]
    public async Task Unfinished_thumbnail_batches_never_publish_or_refetch(string status){
        using var stop=new CancellationTokenSource();
        var terminal=new TaskCompletionSource<ApiResult>();
        var source=new Source{ThumbnailPage=(p,_)=>Task.FromResult(new Page<Thumbnail>([new(p.Paths[0],"AQ==")],null)),ThumbnailTerminal=terminal.Task};
        var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");var read=vm.Thumbnails(["A.png","B.png"],ThumbnailSize.Grid,stop.Token);
        Assert.False(read.IsCompleted);
        if(status==ApiResult.Ok)stop.Cancel();
        terminal.SetResult(new(status));
        if(stop.IsCancellationRequested)await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>read);
        else await Assert.ThrowsAsync<System.IO.IOException>(()=>read);
        Assert.Equal(stop.Token,Assert.Single(source.Reads).Token);
    }
    [Fact] public async Task Hiding_resumes_the_cursor_and_a_late_folder_frame_cannot_replace_search_results(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);Assert.Equal("Added",Assert.Single(vm.Rows).Name);var open=source.Reads.Last();Assert.Equal("two",Assert.IsType<FolderChanges>(open.Input).Cursor);
        vm.SetVisible(false);Assert.True(open.Token.IsCancellationRequested);vm.SetVisible(true);Assert.Equal("two",Assert.IsType<FolderChanges>(source.Reads.Last().Input).Cursor);
        Assert.Single(source.Reads,r=>r.Input is FolderChildren);vm.Search="needle";Assert.DoesNotContain(source.Reads,r=>r.Input is ItemSearch);
        await vm.SubmitSearch.ExecuteAsync();await open.Page(Source.Frame(new("Late",false),new("Stale",false)));Assert.Empty(vm.Rows);Assert.Equal(ClientText.Format(ClientKey.FilesPartialSearch,"fixture"),vm.ErrorMessage);Assert.IsType<ItemSearch>(source.Reads.Last().Input);
        vm.SetVisible(false);
    }
    [Fact] public void A_listed_row_whose_name_is_not_one_folder_level_is_not_shown(){
        var source=new Source{Children=[new("Kept",false),new("Other/Nested",false)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.SetVisible(true);
        Assert.Equal("Kept",Assert.Single(vm.Rows).Name);
        vm.SetVisible(false);
    }
    /// <summary>Checks that bulk links copy only successes and failed retry preserves the account.</summary>
    [Fact] public async Task Bulk_links_copy_only_successes_and_failed_retry_preserves_the_account(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("first");vm.Selection([new(new("A",false,Id:"id:a"),""),new(new("B",false,Id:"id:b"),"")]);
        int calls=0;source.Action=async (job,output)=>{var link=Assert.IsType<ItemLink>(job);Assert.Equal("first",link.Account);calls++;
            if(calls==1){Assert.Equal(new[]{"A","B"},link.Paths);await output(JsonSerializer.SerializeToElement(new ItemOutcome("A",ApiResult.Ok,Value:"https://example.invalid/a"),ApiWire.Json));}
            else Assert.Equal(new[]{"B"},link.Paths);
            await output(JsonSerializer.SerializeToElement(new ItemOutcome("B",ApiResult.Failed,"denied"),ApiWire.Json));return new(ApiResult.Partial);};
        await vm.RowActions.Single(a=>a.Label=="Copy Link").Command.ExecuteAsync();vm.Scope("other");await Assert.Single(vm.Actions).Retry.ExecuteAsync();
        Assert.Equal(2,calls);Assert.Equal("https://example.invalid/a",Assert.Single(actions.CopiedTexts));
    }
    /// <summary>Cancelling a retry keeps the unsent failures for the next retry.</summary>
    [Fact] public async Task Cancelling_a_retry_leaves_unsent_failures_available_for_the_next_retry(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.Selection([new(new("A",false,Id:"id:a"),""),new(new("B",false,Id:"id:b"),"")]);
        source.Action=async (input,output)=>{foreach(var path in ((ItemLink)input).Paths)await output(JsonSerializer.SerializeToElement(new ItemOutcome(path,ApiResult.Failed),ApiWire.Json));return new(ApiResult.Partial);};
        await vm.RowActions.Single(a=>a.Label=="Copy Link").Command.ExecuteAsync();var job=Assert.Single(vm.Actions);
        var first=new TaskCompletionSource<ApiResult>();var sent=new List<string>();
        source.Action=(input,_)=>{sent.Add(Assert.Single(((ItemLink)input).Paths));return first.Task;};
        var retry=job.Retry.ExecuteAsync();await job.Cancel.ExecuteAsync();Assert.True(source.Reads.Last().Token.IsCancellationRequested);
        first.SetResult(new(ApiResult.Cancelled));await retry;Assert.Equal(new[]{"A"},sent);
        Assert.True(job.Retry.CanExecute(null));await job.Retry.ExecuteAsync();Assert.Equal(new[]{"A","B"},sent);
    }
    /// <summary>Checks that delete requires confirmation before submitting any selected id.</summary>
    [Fact] public async Task Delete_requires_confirmation_before_submitting_any_selected_id(){
        var source=new Source();var actions=new RecordingExternalActions();var dialogs=new RecordingDialogService{ConfirmResult=false};var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{},dialogs);
        vm.Scope("account");vm.Selection([new(new("Folder",true,Id:"id:f"),"")]);await vm.DeleteFiles.ExecuteAsync();
        Assert.True(Assert.Single(dialogs.Confirmations).IsDestructive);Assert.Empty(source.Reads);Assert.Empty(vm.Actions);
    }
    /// <summary>Checks that deleted items are generic and never open a replacement online.</summary>
    [Fact] public async Task Deleted_items_are_generic_and_never_open_a_replacement_online(){
        var source=new Source{Children=[new("Gone",false,Deleted:true)]};var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account");vm.ShowDeleted=true;vm.SetVisible(true);
        Assert.True(Assert.IsType<FolderChildren>(source.Reads[0].Input).IncludeDeleted);var row=Assert.Single(vm.Rows);
        vm.Selection([row]);Assert.False(vm.OpenOnline.CanExecute(null));Assert.Equal("delete",row.Icon);
        await source.Reads.Last().Page(Source.Frame(new FolderChild("Child",false,Deleted:true)));Assert.Equal(2,vm.Rows.Count);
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
    /// <summary>A complete answer without a single frame, as the host gives for no results, empties the list.</summary>
    [Fact] public async Task A_search_that_finds_nothing_again_leaves_no_old_row(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        source.Search=async output=>{await output(Source.Frame(new FolderChild("Gone",false)));return new(ApiResult.Ok);};
        vm.Scope("account");vm.SetVisible(true);vm.Search="needle";await vm.SubmitSearch.ExecuteAsync();Assert.Equal("Gone",Assert.Single(vm.Rows).Name);
        source.Search=_=>Task.FromResult(new ApiResult(ApiResult.Ok));await vm.Retry.ExecuteAsync();
        Assert.Equal(2,source.Reads.Count(r=>r.Input is ItemSearch));Assert.Empty(vm.Rows);Assert.False(vm.HasError);
        vm.SetVisible(false);
    }
}
