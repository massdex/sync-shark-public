using System.Runtime.CompilerServices;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Completed activity rows keep the outcome, not the original transfer request.</summary>
public sealed class FilesJobRetentionTests
{
    /// <summary>A successful bulk request can be collected without dismissing the activity row.</summary>
    [Fact] public void Completed_action_releases_its_request(){
        var source=new FilesReadTests.Source();var external=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,external),external,()=>{},()=>{});
        var request=Complete(vm,source);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        Assert.False(request.IsAlive);Assert.False(Assert.Single(vm.Actions).Retry.CanExecute(null));
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Complete(FilesViewModel vm,FilesReadTests.Source source){
        vm.Scope("account");vm.Selection([new(new("A",false,Id:"id:a"),"")]);
        source.Action=async (job,output)=>{await output(JsonSerializer.SerializeToElement(new ItemOutcome(((ItemLink)job).Paths.Single(),ApiResult.Ok),ApiWire.Json));return new(ApiResult.Ok);};
        vm.RowActions.Single(a=>a.Label=="Copy link").Command.ExecuteAsync().GetAwaiter().GetResult();
        var request=new WeakReference(Assert.Single(source.Reads).Input);source.Reads.Clear();return request;
    }
}
