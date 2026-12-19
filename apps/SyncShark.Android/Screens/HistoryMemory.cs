using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using SyncShark.Host.Presentation;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Retains accepted history and its opening read, never a screen or a native view.</summary>
internal sealed class HistoryMemory : AndroidX.Lifecycle.ViewModel
{
    internal (ActivityPage Page,ActivityRequest Retry,(bool,string,string,long)? First,int Top,List<HistoryKey> Above,long? Before) Reading,ParentReading;
    internal IReadOnlyList<PairInfo> Pairs=[];
    internal string Instance;
    private readonly SemaphoreSlim gate=new(1,1);
    private CancellationTokenSource opening;
    internal Task Pending {get;private set;}
    internal ActivityRequest Selection {get;private set;}
    internal void Reset() {
        opening?.Cancel();
        opening?.Dispose();
        opening=null;
        Pending=null;
        Selection=null;
        Reading=default;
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
    internal async Task<ActivityRequest> Read(Func<ActivityRequest> build,CancellationToken ct,bool retry=false,Action<DateTime> earlier=null,Func<ActivityRequest,Task<bool>> move=null) {
        await gate.WaitAsync(ct);
        ActivityRequest sent=null;
        try {
            ct.ThrowIfCancellationRequested();
            sent=build();
            if(sent==null) return null;
            if(sent.Action==ActivityRead.Progress) {
                await move(sent);
                return sent;
            }
            var result=await Request(sent,ct,earlier);
            ct.ThrowIfCancellationRequested();
            if(result.Status==ApiResult.Faults.Missing && sent.Action!=ActivityRead.Open) {
                sent=new(ActivityRead.Open,sent.Query,sent.Account,sent.Pair,sent.DetailLog);
                result=await Request(sent,ct,earlier);
                ct.ThrowIfCancellationRequested();
            }
            bool partial=result.Status==ApiResult.Faults.Partial;
            var page=result.IsOk() || partial ? ApiExchange.Optional<ActivityPage>(result):null;
            if(page==null || sent.Action!=ActivityRead.Open && !ActivityReader.AcceptScroll(sent,page.Next,Reading.Above)) {
                if(Reading.Retry?.Action!=ActivityRead.Open) Reading.Retry=sent;
                return null;
            }
            if(sent.Action==ActivityRead.Open) Reading=(page,null,null,0,[],null);
            else Reading.Page=page;
            if(retry || Reading.Retry?.Prefix!=null) Reading.Retry=null;
            else if(Reading.Retry?.Action==ActivityRead.Newer) Reading.Retry=page.Next with {Action=ActivityRead.Newer,Growth=Reading.Retry.Growth};
            if(sent.Action==ActivityRead.Open && partial && result.Reason!=null) Reading.Retry=sent;
            else if(partial && Reading.Retry==null || Reading.Retry?.Action==ActivityRead.Retry) Reading.Retry=page.Next with {Action=ActivityRead.Retry};
            return sent;
        } catch(JsonException) {
            ct.ThrowIfCancellationRequested();
            Reading.Retry??=sent;
            return null;
        }
        finally {gate.Release();}
    }
    private static async Task<ApiResult> Request(ActivityRequest input,CancellationToken ct,Action<DateTime> earlier) {
        var scheduler=TaskScheduler.FromCurrentSynchronizationContext();
        try {
            return await new ScreenHost(ct).Request(ScreenHost.Method(nameof(ActivityRequest)),input,earlier==null?null:output=>
                Task.Factory.StartNew(()=>{
                    ct.ThrowIfCancellationRequested();
                    earlier(output.GetDateTime());
                },ct,TaskCreationOptions.None,scheduler));
        } catch(Exception ex) when(ex is System.ComponentModel.WarningException or JsonException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) {
            return new(ApiResult.Faults.Unavailable,Reason:ex.Message);
        }
    }
}
