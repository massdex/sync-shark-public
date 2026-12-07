using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class FilesReadTests
{
    private sealed class Source : IStructuredHost
    {
        internal List<(object Input,CancellationToken Token,Func<JsonElement,Task> Page)> Reads=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs=>[];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default)=>throw new InvalidOperationException();
        public async Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct){
            Reads.Add((input!,ct,output));
            if(input is FolderChildren folder){await output(Frame(new FolderChild(folder.Path.Length==0?"Root file":"Child",false)));return new(ApiResult.Ok,new FolderCursor("one"));}
            if(input is ItemSearch)return new(ApiResult.Partial,Reason:"fixture");
            if(Reads.Count(r=>r.Input is FolderChanges)==1){await output(Frame(new FolderChild("Root file",false,Deleted:true),new FolderChild("Added",true)));return new(ApiResult.Ok,new FolderCursor("two"));}
            await Task.Delay(Timeout.Infinite,ct);throw new InvalidOperationException();
        }
        internal static JsonElement Frame(params FolderChild[] items)=>JsonSerializer.SerializeToElement(items,ApiWire.Json);
    }
    [Fact] public async Task Hiding_resumes_the_cursor_and_a_late_folder_frame_cannot_replace_search_results(){
        var source=new Source();var actions=new RecordingExternalActions();var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{});
        vm.Scope("account");vm.SetVisible(true);Assert.Equal("Added",Assert.Single(vm.Rows).Name);var open=source.Reads.Last();Assert.Equal("two",Assert.IsType<FolderChanges>(open.Input).Cursor);
        vm.SetVisible(false);Assert.True(open.Token.IsCancellationRequested);vm.SetVisible(true);Assert.Equal("two",Assert.IsType<FolderChanges>(source.Reads.Last().Input).Cursor);
        Assert.Single(source.Reads,r=>r.Input is FolderChildren);vm.Search="needle";Assert.DoesNotContain(source.Reads,r=>r.Input is ItemSearch);
        await vm.SubmitSearch.ExecuteAsync();await open.Page(Source.Frame(new("Late",false),new("Stale",false)));Assert.Empty(vm.Rows);Assert.True(vm.HasError);Assert.IsType<ItemSearch>(source.Reads.Last().Input);
        vm.SetVisible(false);
    }
}
