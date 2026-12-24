using System.IO;
using System.IO.Pipes;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests;

/// <summary>Checks what the Explorer commands open and how a second launch reaches the running Desktop.</summary>
public sealed class ExplorerMenuTests
{
    [Fact]
    public async Task Both_commands_use_current_deepest_pair_and_keep_the_first_tie()
    {
        var temp=Directory.CreateTempSubdirectory();
        try {
            var inner=temp.CreateSubdirectory("inner");
            var folder=inner.CreateSubdirectory("sub");
            var file=Path.Combine(folder.FullName,"A #&%.txt");
            File.WriteAllText(file,"");
            var host=TestHost.CreateHost();
            var status=await TestHost.ReadStatusAsync(host);
            PairInfo[] pairs=[TestHost.Pair("outer","Outer",temp.FullName,"/","a"),TestHost.Pair("first","First",inner.FullName,"/Nested Root","a"),TestHost.Pair("second","Second",inner.FullName,"/Wrong","a")];
            var proxy=new TestHostProxy(host){StatusHook=_=>Task.FromResult(status with { Pairs = pairs })};
            var external=new RecordingExternalActions();
            using var shell=new ShellViewModel(proxy,new SynchronousDispatcher(),new RecordingDialogService(),external,new ReleasedCommandHost(pairs));
            async Task Click(string id,string path,bool forwarded=false) {
                var request=ExplorerRequest.Parse([ExplorerHandlers.Argument,id,path])!;
                await ExplorerMenu.Dispatch(forwarded?ExplorerRequest.Deserialize(request.Serialize()):request,shell);
            }
            foreach(var warm in new[]{false,true}) {
                var page=shell.CurrentViewModel;
                await Click("web",temp.FullName,warm);
                Assert.Equal(DropboxFolderLink.Home,external.OpenedLinks.Last());
                await Click("web",folder.FullName,warm);
                Assert.EndsWith("/Nested%20Root/sub",external.OpenedLinks.Last());
                await Click("web",file,warm);
                Assert.EndsWith("/Nested%20Root/sub?preview=A%20%23%26%25.txt",external.OpenedLinks.Last());
                Assert.Same(page,shell.CurrentViewModel);
                await Click("open",inner.FullName,warm);
                Assert.Same(shell.PairsPage,shell.CurrentViewModel);
                Assert.Equal("first",shell.PairsPage.Selected?.Definition.Id);
                await Click("open",file,warm);
                Assert.Same(shell.Runs,shell.CurrentViewModel);
                Assert.Equal("first",shell.Runs.SelectedPair?.PairId);
            }
            await Assert.ThrowsAsync<InvalidDataException>(()=>Click("open",temp.Parent!.FullName));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Click("bogus",file));
            proxy.StatusHook=_=>Task.FromResult<StatusRead>(new(new(ApiResult.Unknown),null,[]));
            var count=external.OpenedLinks.Count;
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Click("web",file));
            Assert.True(shell.ShowConnectionPanel);
            Assert.Equal(count,external.OpenedLinks.Count);
        } finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData(false,3,30)]
    [InlineData(true,40,45)]
    public async Task History_uses_retention_and_destination_not_detail(bool folder,int age,int retention)
    {
        var host=TestHost.CreateHost();
        var date=DateTimeOffset.Now.AddDays(-age);
        LogLineInfo Move(string path,string from)=>new(date,new(RunEventKind.Effect,"Move",path,from,"ok"));
        var older=new LogLineInfo(date.AddDays(-retention),new(RunEventKind.Effect,"Move","dir/file","","ok"));
        var lines=new[]{older,Move("dir/file","other/file"),Move("dir2/file","dir/file"),Move("other/file","dir/file")}.Select((l,n)=>l with {RecordStart=n,RecordEnd=n+1}).ToArray();
        HistoryPath? requested=null;
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => {
            requested = q.Query.Path;
            return ViewModels.Runs.RunsViewModelTests.Page(q, lines);
        } };
        using var vm = new RunsViewModel(proxy, new SynchronousDispatcher(), proxy, new RecordingExternalActions()) { RetentionDays = retention };
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,true,TestHost.DesignPairId,(folder?"dir":"dir/file",folder));
        Assert.Equal(new HistoryPath(folder?"dir":"dir/file",folder),requested);
        Assert.Contains(folder?"dir":"dir/file",vm.ScopeText);
        Assert.NotEmpty(vm.Runs);
        Assert.All(vm.Runs,r=>Assert.Equal("dir/file",r.Line.Event.Path));
        Assert.True(vm.Previous.CanExecute(null));
        await vm.Previous.ExecuteAsync();
        Assert.Contains(vm.Runs,r=>r.Line.At==older.At);
        await vm.ClearFilters.ExecuteAsync();
        Assert.Null(vm.ScopeText);
        vm.Period="Retention";
        await vm.Retry.ExecuteAsync();
        Assert.Contains(vm.Runs,r=>r.Line.Event.Path=="other/file");
    }

    [Fact]
    public async Task Warm_launches_accept_distinct_paths_and_plain_raise()
    {
        var names=InstanceName.ForUser(Guid.NewGuid().ToString("N"));
        var accepted=new System.Collections.Concurrent.ConcurrentQueue<ExplorerRequest?>();
        using var owner=new SingleInstance(null,accepted.Enqueue,names);
        Assert.True(owner.IsFirstInstance);
        foreach(var request in new ExplorerRequest?[]{new("open",@"C:\Pair\A"),new("web",@"C:\Pair\B"),null}) {
            using var client=new SingleInstance(request,_=>throw new InvalidOperationException(),names);
            Assert.False(client.IsFirstInstance);
            await client.Forward(request);
        }
        Assert.Equal(new string?[]{@"C:\Pair\A",@"C:\Pair\B",null},accepted.Select(x=>x?.Path));
    }

    [Fact]
    public async Task A_launch_is_accepted_while_another_is_still_connected()
    {
        var names=InstanceName.ForUser(Guid.NewGuid().ToString("N"));
        var accepted=new System.Collections.Concurrent.ConcurrentQueue<ExplorerRequest?>();
        NamedPipeClientStream Connect(int timeout=Timeout.Infinite) { var pipe=new NamedPipeClientStream(".",names.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);pipe.Connect(timeout);return pipe; }
        NamedPipeClientStream? buffered=null,silent=null;
        Task? sent=null;
        // The first request is already written when the owner starts listening, so its read can complete without yielding.
        using var owner=new SingleInstance(new("open",@"C:\Pair\Start"),request=>{
            if(request?.Path==@"C:\Pair\Start") { buffered=Connect();sent=PipeFrame.WriteAsync(buffered,(byte[])[PipeFrame.Call,..System.Text.Encoding.UTF8.GetBytes(new ExplorerRequest("open",@"C:\Pair\A").Serialize())],default); }
            // The readiness probe stays open as the silent peer, so the second launch overlaps an unfinished connection.
            if(request?.Path==@"C:\Pair\A") silent=Connect(0);
            accepted.Enqueue(request);
        },names);
        await sent!;
        Assert.Equal(new byte[]{PipeFrame.Result,(byte)'1'},await PipeFrame.ReadAsync(buffered!,default));
        buffered!.Dispose();
        using var pending=Assert.IsType<NamedPipeClientStream>(silent);
        using var client=new SingleInstance(null,_=>throw new InvalidOperationException(),names);
        await client.Forward(new("open",@"C:\Pair\B"));
        Assert.Equal(new string?[]{@"C:\Pair\Start",@"C:\Pair\A",@"C:\Pair\B"},accepted.Select(x=>x?.Path));
    }
}
