using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using SyncShark.Core.Tests.Store;

namespace SyncShark.Core.Tests.Host;

internal static class IgnoreRuleDeltaChecks
{
    public static async Task Run()
    {
        await using var fixture = new HostContractChecks.Fixture();
        await fixture.Start();
        var pair = await fixture.AddPaused("Pair A");
        var api = new HostApi(fixture.Host,fixture.Commands);
        Task<ApiResult> Update(PairUpdate update) => api.Call(ApiWire.CallFrame("pair.update",update,api.instance),default);
        var rule = new IgnoreRule(IgnoreRule.KindName.FileExtension,"TMP");
        var add = new PairUpdate(pair.Id, IgnoreRuleDelta: new(rule,true));
        var remove = new PairUpdate(pair.Id, IgnoreRuleDelta: new(rule,false));
        var independent = new IgnoreRule(IgnoreRule.KindName.FolderName,"cache");
        await fixture.Call(0,"ignores","set","--pair",pair.Id,"--rules",IgnoreRule.Format(independent));
        Check.Require((await Update(add)).Value is PairDef added &&
            added.Rules.Ignores.SequenceEqual(IgnoreRule.Normalize([independent,rule])),"Adding a rule lost the independent CLI edit");
        Check.Require((await Update(add with { Ignores = [] })).Status == ApiResult.Invalid,
            "Accepted a whole-list replacement with a single-rule edit");
        Check.Require((await Update(remove)).Value is PairDef removed &&
            removed.Rules.Ignores.SequenceEqual([independent]),"Removing one rule changed an unrelated rule");
        await Spellings(fixture,pair.Id);
        await Edits(fixture,pair.Id);
        await Refusals(fixture,pair.Id);
    }

    private static IgnoreRule File(string value) => new(IgnoreRule.KindName.FileName,value);

    private static async Task Spellings(HostContractChecks.Fixture f,string id)
    {
        var api = new HostApi(f.Host,f.Commands);
        var raw=File("J\u030C"); var saved=File("j\u030C"); var composed=File("\u01F0");
        async Task Delta(IgnoreRule rule,bool add,params IgnoreRule[] expected) {
            var reply=await api.Call("pair.update",new PairUpdate(id,IgnoreRuleDelta:new(rule,add)));
            Check.Require(ApiExchange.Required<PairDef>(reply).Rules.Ignores.SequenceEqual(expected) &&
                f.Host.Store!.Pairs.Find(id)!.Rules.Ignores.SequenceEqual(expected),"Single edit changed an exact identity");
        }
        await f.Call(0,"ignores","set","--pair",id,"--rules","none");
        await Delta(raw,true,saved);
        await Delta(composed,true,saved,composed);
        await Delta(saved,false,composed);
        await Delta(raw,true,saved,composed);
        await Delta(raw,false,composed);
        await f.Call(0,"ignores","set","--pair",id,"--rules","FileName:J\u030C;FileName:J\u030C");
        var listed=await f.Call(0,"ignores","list","--pair",id);
        Check.Require(listed.Contains(IgnoreRule.Format(saved),StringComparison.Ordinal),"CLI changed a listed spelling");
        await f.Call(0,"ignores","set","--pair",id,"--rules",IgnoreRule.Format(saved));
        await f.Restart();
        Check.Require(f.Host.Store!.Pairs.Find(id)!.Rules.Ignores.SequenceEqual([saved]),"CLI replay changed a saved spelling");
    }

    private static async Task Edits(HostContractChecks.Fixture f,string id)
    {
        var api=new HostApi(f.Host,f.Commands); var db=f.Host.Store!;
        var a=File("a"); var b=File("b"); var c=File("c"); var d=File("d"); var e=File("e");
        var owed=db.Pairs.RepairOwed(id);
        Check.Require(owed is { Requested:true },"Restart lost the paused removal");
        async Task Save(PairUpdate update,params IgnoreRule[] expected) {
            var reply=ApiExchange.Required<PairDef>(await api.Call("pair.update",update));
            Check.Require(reply.Rules.Ignores.SequenceEqual(expected) && db.Pairs.Find(id)!.Rules.Ignores.SequenceEqual(expected) &&
                db.Pairs.RepairOwed(id)==owed,"Wrong editor response, stored rules or folded request");
        }
        await f.Call(0,"ignores","set","--pair",id,"--rules","FileName:a;FileName:c");
        var edit=PairDraft.IgnoreEdit(id,[a],[a,b])!;
        await Compatibility(f,edit,[a,c]);
        await Save(edit,a,b,c);
        await Save(new(id,[a,c],OriginalIgnores:[a,b,c]),a,c);
        await Save(new(id,[a],OriginalIgnores:[a,c]),a);
        await Save(new(id,[]));
        await Save(edit,b);
        await Save(new(id,[a,b],OriginalIgnores:[]),a,b);
        var replace=new PairUpdate(id,[d,e],OriginalIgnores:[a,b]);
        var add=new PairUpdate(id,IgnoreRuleDelta:new(c,true));
        var replies=await HostWaits.Comes("both edits were answered",Task.WhenAll(api.Call("pair.update",replace),api.Call("pair.update",add)));
        var sets=replies.Select(reply=>string.Join(';',ApiExchange.Required<PairDef>(reply).Rules.Ignores.Select(IgnoreRule.Format))).ToArray();
        Check.Require(sets is ["FileName:d;FileName:e","FileName:c;FileName:d;FileName:e"] or
            ["FileName:c;FileName:d;FileName:e","FileName:a;FileName:b;FileName:c"],"An edit leaked intermediate rules");
        await f.Call(0,"ignores","set","--pair",id,"--rules","FileName:a;FileName:b");
        Check.Require(db.Pairs.Find(id)!.Rules.Ignores.SequenceEqual([a,b]),"CLI did not replace the current list");
        var odd=new IgnoreRule(IgnoreRule.KindName.FolderName,"x;y");
        await Save(PairDraft.IgnoreEdit(id,[a,b],PairDraft.Ignores([a,b],odd))!,a,b,odd);
        Check.Require(PairDraft.IgnoreEdit(id,[a,b,odd],PairDraft.Ignores([a,b,odd]))==null,"An opened list counted as an edit");
        await Save(PairDraft.IgnoreEdit(id,[a,b,odd],[a,b])!,a,b);
        foreach(var name in new[]{""," ","x:y"}) {
            try { PairDraft.Ignores([a],odd with {Value=name}); }
            catch(InvalidDataException refused) when(refused.Message==Text.Get(TextKey.InvalidIgnoreValue)) { continue; }
            throw new InvalidDataException("Accepted an empty name or one with a colon");
        }
        var extension=new IgnoreRule(IgnoreRule.KindName.FileExtension,".tmp");
        IgnoreRule[] original=[extension,File("foo"),File("οσ")];
        await Save(new(id,original),original);
        SettingsFileChecks.Raw(db,"CREATE TRIGGER reject BEFORE UPDATE OF state_json ON pair BEGIN SELECT RAISE(ABORT,'unexpected write'); END");
        try {
            foreach (var sigma in new[]{"ΟΣ","Οσ"}) {
                Check.Require(IgnoreRule.Normalize([File(sigma)]).Single().Value=="οσ","Changed invariant sigma mapping");
                await Save(new(id,[File("Foo"),File("Foo"),File(sigma),extension with {Value="TMP"}],OriginalIgnores:original),original);
            }
        } finally { SettingsFileChecks.Raw(db,"DROP TRIGGER reject"); }
    }

    // Freeze the old input shape at the real dispatch boundary, which rejects unknown fields before the handler.
    private sealed record PriorUpdate([property: System.Text.Json.Serialization.JsonRequired] string Id, IgnoreRule[]? Ignores=null,
        bool? NewFilesOnlineOnly=null, bool? DropboxIcon=null, string? Name=null, PairUpdate.RuleChange? IgnoreRuleDelta=null, string? FixWindowsNames=null);

    private static async Task Compatibility(HostContractChecks.Fixture f,PairUpdate edit,IgnoreRule[] current)
    {
        var prior=new HostDispatch(f.Host); var calls=0;
        prior.Bind<PriorUpdate>(nameof(PairUpdate),(_,_)=>{ calls++; return Task.FromResult(ApiResult.Success); });
        Task<ApiResult> Send(PairUpdate request)=>prior.Call(ApiWire.CallFrame("pair.update",request,prior.instance),default);
        Check.Require((await Send(edit)).Status==ApiResult.Invalid && calls==0 &&
            f.Host.Store!.Pairs.Find(edit.Id)!.Rules.Ignores.SequenceEqual(current),"Old receiver accepted an editor replacement");
        Check.Require((await Send(edit with { OriginalIgnores=null })).IsOk() && calls==1,"Old receiver rejected ordinary CLI input");
        var empty=PairDraft.IgnoreEdit(edit.Id,[],edit.Ignores!)!;
        Check.Require(JsonSerializer.SerializeToElement(empty,ApiWire.Json).GetProperty("originalIgnores").GetArrayLength()==0,"Omitted empty editor baseline");
    }

    private static async Task Refusals(HostContractChecks.Fixture f,string id)
    {
        var api=new HostApi(f.Host,f.Commands); var db=f.Host.Store!;
        Task<ApiResult> Send(PairUpdate edit)=>api.Call(ApiWire.CallFrame("pair.update",edit,api.instance),default);
        await db.Pairs.SetRepairOwedAsync(id,()=>null,true,default);
        var original=db.Pairs.Find(id)!.Rules.Ignores.ToArray(); var valid=new PairUpdate(id,[File("b")],OriginalIgnores:original);
        Check.Require((await Send(valid with {Ignores=[File("b"),File("bad/path")]})) is {Status:ApiResult.Refused,Refusal:TextKey.InvalidIgnoreValue},"Missing invalid rule refusal");
        var invalid=File("x") with { Kind=(IgnoreRule.KindName)(-1) };
        Check.Require(IgnoreRule.Edit([],null,[invalid],out _)==TextKey.UnsupportedIgnoreKind,"Unsupported kind lost its refusal key");
        foreach(var bad in new[]{valid with {Ignores=null},valid with {Ignores=null,Name="Changed"},valid with {Name="Changed"},
            valid with {NewFilesOnlineOnly=true},valid with {DropboxIcon=true},valid with {FixWindowsNames=PairUpdate.On},
            valid with {IgnoreRuleDelta=new(File("x"),true)},valid with {OriginalIgnores=[null!]},valid with {OriginalIgnores=[File(null!)]},
            valid with {Ignores=[null!]},valid with {Ignores=[File(null!)]}})
            Check.Require((await Send(bad)).Status==ApiResult.Invalid,"Accepted a malformed or mixed edit");
        Check.Require((await api.Call("pair.update",new { id,ignores=new[]{new {kind="bogus",value="x"}} })).Status==ApiResult.Invalid &&
            db.Pairs.Find(id)!.Rules.Ignores.SequenceEqual(original),"Invalid wire input changed rules");
        using var stop=new CancellationTokenSource();
        Task<ApiResult>? waiting=null;
        await db.Write(_=>{
            waiting=api.Call(ApiWire.CallFrame("pair.update",valid,api.instance),stop.Token);
            Check.Require(!waiting.IsCompleted && f.Host.Gate.CurrentCount==0,"Edit did not wait for the writer");
            stop.Cancel(); return 0;
        },default);
        try { await HostWaits.Comes("the cancelled edit ended",waiting!); throw new InvalidDataException("Cancelled edit completed"); }
        catch(OperationCanceledException e) when(e.CancellationToken==stop.Token) { }
        Check.Require(db.Pairs.Find(id)!.Rules.Ignores.SequenceEqual(original) && db.Pairs.RepairOwed(id)==null,"Invalid or cancelled edit committed work");
        // The first lookup sees healthy state. The queued writer sees a JSON null only after this transaction commits.
        SettingsFileChecks.Raw(db,"CREATE TABLE intact AS SELECT state_json FROM pair");
        try {
            Task<ApiResult>? pending=null;
            await db.Write(c=>{
                using var cmd=c.Connection.CreateCommand(); cmd.Transaction=c.Transaction; cmd.CommandText="UPDATE pair SET state_json='null'";
                var rows=cmd.ExecuteNonQuery(); pending=Send(valid);
                Check.Require(rows==1 && !pending.IsCompleted && f.Host.Gate.CurrentCount==0,"Edit did not reach the held writer");
                return rows;
            },default);
            foreach (var refusal in new[]{await HostWaits.Comes("the queued edit answered its client",pending!),await Send(valid)})
                Check.Require(refusal is {Status:ApiResult.Refused,Refusal:TextKey.RequestFailed} && refusal.Reason==Text.Get(TextKey.RequestFailed) && refusal.ShownReason()==refusal.Reason,
                    $"A damaged pair record became an ignore refusal or showed its raw text: {refusal.Refusal} {refusal.Reason}");
        } finally { SettingsFileChecks.Raw(db,"UPDATE pair SET state_json=(SELECT state_json FROM intact); DROP TABLE intact"); }
        Check.Require((await Send(valid)).IsOk() && db.Pairs.Find(id)!.Rules.Ignores.SequenceEqual([File("b")]),"Corrected edit failed");
    }
}
