using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Host.Presentation;
using SyncShark.Cli.Shared;

namespace SyncShark.Android.Screens;

/// <summary>Retains accepted history and its opening read, never a screen or a native view.</summary>
internal sealed class HistoryMemory : AndroidX.Lifecycle.ViewModel
{
    // Above belongs to Page: without a page it is not read.
    internal (ActivityPage? Page,ActivityRequest? Retry,(bool,string?,string?,long)? First,int Top,List<HistoryKey> Above,long? Before) Reading,ParentReading;
    internal IReadOnlyList<PairInfo> Pairs=[];
    internal string? Instance;
    /// <summary>The arrivals of another device up to which the rows were read.</summary>
    internal int Arrivals;
    /// <summary>The way to the host.</summary>
    internal Call Request=(method,input,token,progress)=>new ScreenHost(token).Request(method,input,progress);
    private readonly SemaphoreSlim gate=new(1,1);
    private CancellationTokenSource? opening;
    internal Task? Pending {get;private set;}
    internal ActivityRequest? Selection {get;private set;}
    internal void Reset() {
        EndOpening();
        Reading=default;
    }
    /// <summary>Ends the opening read and keeps the rows that were accepted; without a page the selection is opened anew.</summary>
    internal void EndOpening() {
        opening?.Cancel();
        opening?.Dispose();
        opening=null;
        Pending=null;
        Selection=null;
    }
    protected override void OnCleared() {
        Reset();
        base.OnCleared();
    }
    internal void Open(ActivityRequest request,bool retain) {
        var prior=Reading;
        Reset();
        Selection=request;
        if(retain) Reading=prior;
        opening=new();
        Pending=Read(()=>request,opening.Token);
    }
    internal async Task<ActivityRequest?> Read(Func<ActivityRequest?> build,CancellationToken ct,Func<ActivityRequest,Task<bool>>? move=null) {
        await gate.WaitAsync(ct);
        ActivityRequest? sent=null;
        try {
            ct.ThrowIfCancellationRequested();
            sent=build();
            if(sent==null) return null;
            if(sent.Action==ActivityRead.Progress) {
                if(move!=null) await move(sent);
                return sent;
            }
            var (result,page)=await Page(sent,ct);
            ct.ThrowIfCancellationRequested();
            if(ActivityClient.Reopened(sent,result) is {} again) {
                sent=again;
                (result,page)=await Page(sent,ct);
                ct.ThrowIfCancellationRequested();
            }
            if(!ActivityClient.AcceptRead(sent,page,result.Reason ?? result.Refusal?.ToString(),Reading.Above,ref Reading.Page,ref Reading.Retry)) return null;
            if(sent.Action==ActivityRead.Open) Reading=(Reading.Page,Reading.Retry,null,0,[],null);
            return sent;
        }
        finally {gate.Release();}
    }
    private async Task<(ApiResult Result,ActivityPage? Page)> Page(ActivityRequest input,CancellationToken ct) {
        try {
            var result=await Request(ScreenHost.Method(nameof(ActivityRequest)),input,ct,null);
            return (result,result.IsOk() || result.Status==ApiResult.Faults.Partial ? ApiExchange.Optional<ActivityPage>(result):null);
        } catch(Exception ex) when(InlineFolderLoad.Expected(ex)) {
            return (new(ApiResult.Faults.Unavailable,Reason:LogFiles.Report(nameof(ActivityRequest),ex)),null);
        }
    }
}
