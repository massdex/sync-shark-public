using System.Text.Json;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Android Home's recent activity read over scripted host replies: period counts and the newest file rows that fit.</summary>
internal static class HomeHistoryReaderTests
{
    internal static async Task Run()
    {
        var day=DateTime.Today; var start=new RunHistory(RunHistory.Repair,LogLine.Automatic,new DateTimeOffset(day.AddHours(12)),RunHistory.Running);
        LogLineInfo Upload(string path,DateTime at)=>new(new DateTimeOffset(at),new(RunEventKind.Effect,"Upload",path,"","Remote"));
        // The run boundaries are newer than every file row, so a reader that admitted them would displace a file row from the two kept.
        LogLineInfo[] lines=[new(start.Start,RunEvent.Parse(start.Line())),Upload("a.txt",day.AddHours(9)),Upload("b.txt",day.AddHours(11)),
            new(start.Start,RunEvent.Parse((start with {Outcome=RunHistory.Completed}).Line())),Upload("c.txt",day.AddHours(10)),Upload("old.txt",day.AddHours(-12))];
        Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task> progress)=>Task.FromResult(input is RunList
            ? new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",DateTime.UtcNow,true)],null))
            : new ApiResult(ApiResult.Ok,new LinePage(lines,lines.Length,null)));
        var pair=new PairInfo(new("pair","Pair A","/local","/Pair","fixture","account",new([],[]),null,null),false,null,null,null,HistoryReadable:true,CurrentLog:"log");
        HomeChanges counts=null; List<HistoryRow> preview=null; int published=0;
        await HomeHistoryReader.Read(new ScreenHost(CancellationToken.None,Reply),pair,day,ActivityFilter.Today,2,null,(c,p)=>{published++;counts=c;preview=p;},CancellationToken.None);
        Check.Require(published==1,"Android Home published "+published+" times");
        // Every upload in the period counts, though only the two newest file rows fit and run boundaries show no row.
        Check.Require(counts[RunHistory.Upload]==3,"Android Home counts: "+counts[RunHistory.Upload]);
        Check.Require(string.Join(",",preview.Select(r=>r.Line.Event.Path))=="b.txt,c.txt","Android Home preview: "+string.Join(",",preview.Select(r=>r.Line.Event.Path)));
    }
}
