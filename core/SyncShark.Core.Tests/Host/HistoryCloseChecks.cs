using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>The last byte of the retired log is proved after the command, not at member removal.</summary>
internal static class HistoryCloseChecks
{
    internal static async Task Run(){
        await using var fixture=new HostContractChecks.Fixture(databaseName:"history-fixture.db");await fixture.Start();
        var pair=await fixture.Add("Pair");var host=fixture.Host;var api=new HostApi(host,fixture.Commands);
        async Task<ApiResult> Call<T>(string method,T input){var result=await api.Call(method,input);Check.Require(result.IsOk(),method+": "+result.Status);return result;}
        var original=host.CurrentLog(pair.Id)!;
        await Call("pair.update",new PairUpdate(pair.Id,Name:"New name"));
        Check.Require(ReferenceEquals(original,host.CurrentLog(pair.Id)),"An ordinary Save replaced the writer");
        async Task Close(Func<Task> change,bool pause){
            var log=host.CurrentLog(pair.Id)!;var cursor=log.Snapshot.Position;var label=pause?"before-pause":"before-save";
            var open = new ActivityRequest(ActivityRead.Open,new(DateTime.MinValue,DateTime.MaxValue,ActivityFilter.FileChanges,label,[],[]),Pair:pair.Id);
            var before = ApiExchange.Optional<ActivityPage>(await Call("activity.page",open))!;
            // Cross an interval before retiring so Growth must request the final append, not just the current writer.
            log.Line(LogLine.Of("Stage","work","",new string('a',host.Settings.LogReadBufferBytes),""));
            log.Line(LogLine.Effect("Upload",label,"","Remote",1));
            await change();var wake=ApiExchange.Optional<Wake>(await HostWaits.Comes("the retired log's end reached its follower",Call("host.watch",new Watch(host.Changes.Generation,pair.Id,log.Id,cursor))))!;
            Check.Require(wake.Closed && wake.Available && wake.Position>cursor && wake.Fault==null,"missing proved final boundary");
            // A follower whose writer went unavailable watches with no position; the retired log still owes it the proved final boundary.
            var closing=await HostWaits.Comes("the retired log's end reached a follower without a position",
                host.Changes.Watch(new Watch(host.Changes.Generation,pair.Id,log.Id){FollowActivity=false},default));
            Check.Require(closing.Closed && closing.Available && closing.Position==wake.Position && closing.Fault==null,"recovering watch missed the proved final boundary");
            var activity = ApiExchange.Optional<ActivityPage>(await Call("activity.page",before.Next with {
                Action = ActivityRead.Newer, Growth = new(pair.Id,log.Id,wake.Position) }))!;
            Check.Require(activity.Rows.Count(r => r.Line.Event.Path == label && r.Line.Log == log.Id) == 1 &&
                activity.Next.Positions!.Single(p => p.Log == log.Id).Forward == wake.Position,"Activity did not drain the retired writer");
            var request=new RunLines(pair.Id,log.Id,cursor,ShowFiles:true,End:wake.Position);
            var page=ApiExchange.Optional<LinePage>(await Call("run.lines",request))!;
            Check.Require(page.Items.Count(i=>i.Event.Path==label)==1 && (!pause || page.Items.Last().Event.What==nameof(TextKey.StagePaused)),"lost or repeated final item/stage");
            var drained=ApiExchange.Optional<LinePage>(await Call("run.lines",request with {After=page.Position}))!;
            Check.Require(drained.Items.Count==0,"final range delivered twice");
        }
        await Close(()=>Call("pair.setPaused",new SetPaused(true,pair.Id)),true);
        await Call("pair.setPaused",new SetPaused(false,pair.Id));
        // A network hold ends the session with an AutoSync Paused record and no Pause stage.
        await Close(()=>host.SetRunnersHeldAsync(true,CancellationToken.None),false);
        await host.SetRunnersHeldAsync(false,CancellationToken.None);
        var replacement=fixture.Folder.CreateSubdirectory("Replacement").FullName;
        await Close(()=>Call("pair.acceptRoots",new AcceptRoots(pair.Id,OptionKeys.FirstSyncValue,Local:replacement)),false);
        // A retired ID with no readable final marker has no proof to wait for: both request shapes end at once with the read fault.
        var unproved=ResourceNames.NewId();
        var positioned=await HostWaits.Comes("an unproved log answered its follower",
            host.Changes.Watch(new Watch(host.Changes.Generation,pair.Id,unproved,0){FollowActivity=false},default));
        var recovering=await HostWaits.Comes("an unproved log answered a follower without a position",
            host.Changes.Watch(new Watch(host.Changes.Generation,pair.Id,unproved){FollowActivity=false},default));
        Check.Require(!positioned.Available && !positioned.Closed && positioned.Fault==ApiResult.Missing,"unproved retired log answered a positioned watch with progress");
        Check.Require(recovering.Available && recovering.Position==null && !recovering.Closed && recovering.Fault==ApiResult.Missing,"unproved retired log kept a recovering watch waiting");
    }
}
