using SyncShark.Core.Act;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    private static async Task QueuedRestore(Db db, PairDef pair, Actor engine, ILocalFiles files, Provider provider, RemoteFacts remote, string retained)
    {
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("queued",remote with { Id="old/a" }),new("full",remote)],null,default);
        Step Download(string name) => new(Op.Download,db.Pairs.Find(pair.Id,PathNames.Key(name))!);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var waiting = false;
        provider.AdmitRestore = token => { waiting = true; return Task.Delay(Timeout.Infinite,token).WaitAsync(stop.Token); };
        provider.Admit = (_,_) => throw new InsufficientSpaceException(new IOException());
        try { await engine.RunAsync([Download("queued"),Download("full")],true,stop.Token); throw new InvalidDataException("Full disk went unnoticed"); }
        catch (InsufficientSpaceException) { }
        finally { provider.AdmitRestore = null; provider.Admit = null; }
        Check.Require(waiting && File.Exists(retained) && !File.Exists(Path.Combine(pair.LocalRoot,"queued")) &&
            Download("queued").Row is { Base: null, LastError: null }, "A queued restore started or settled after the disk filled");
        // The file is left out while its restore waits for its turn.
        var rules = pair;
        var leaving = new Actor(pair,()=>new(rules),db.Observed,db.Base,files,provider,provider,SettingsParser.Load(),new Sink(),TimeProvider.System,()=>{});
        provider.AdmitRestore = _ => { rules = pair with { Rules = pair.Rules with { Exclusions = [new("queued")] } }; return Task.CompletedTask; };
        try { await leaving.RunAsync([Download("queued")],true,default); }
        finally { provider.AdmitRestore = null; }
        Check.Require(rules != pair && File.Exists(retained) && !File.Exists(Path.Combine(pair.LocalRoot,"queued")) && provider.Downloads == 0 &&
            Download("queued").Row is { Base: null, LastError: null }, "A file left out while its restore waited came back from the bin, or is reported");
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("queued",null),new("full",null)],null,default);
    }

    private static async Task Recovery()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var root = pc.At("recovery");
        ILocalFiles files = new LocalWrites { RecoveryRoot = root };
        byte[] bytes = [1,2,3];
        var provider = new Provider { DownloadBytes = bytes };
        using var digest = provider.NewHash(); digest.Append(bytes);
        var remote = new RemoteFacts(false,"id","revision",digest.Finish(),bytes.Length,1);
        var database = pc.At("fixture.db");
        string At(string path) => Path.Combine(pair.LocalRoot, path);
        Actor Engine(Db db) => new(pair,()=>new(pair),db.Observed,db.Base,files,provider,provider,SettingsParser.Load(),new Sink(),TimeProvider.System,()=>{});
        const string nested = "old/Cafe\u0301";
        Directory.CreateDirectory(At(nested));
        long original;
        await using (var db = await Db.OpenAsync(database,default))
        {
            await db.Pairs.AddAsync(pair,default);
            var actor = Engine(db);
            foreach (var name in new[] { "old", nested, nested + "/a", "old/b" })
            {
                var facts = Directory.Exists(At(name)) ? new RemoteFacts(true,name,null,null,0,1) : remote with { Id = "old/" + PathNames.Name(name) };
                if (!facts.IsFolder) { File.WriteAllBytes(At(name),bytes); File.SetLastWriteTimeUtc(At(name),DateTime.UnixEpoch); }
                await db.Observed.ApplyLocalAsync(pair.Id,[new(name.EndsWith("/a",StringComparison.Ordinal) ? name.ToLowerInvariant() : name,files.Read(pair,name))],null,default);
                await db.Observed.ApplyRemoteAsync(pair.Id,[new(name,facts)],null,default);
                await actor.RunAsync([new(Op.Record,db.Pairs.Find(pair.Id,PathNames.Key(name))!)],true,default);
            }
            original = files.Read(pair,nested + "/a")!.FileId;
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("old",null)],null,default);
            await actor.RunAsync([new(Op.DeleteLocal,db.Pairs.Find(pair.Id,PathNames.Key("old"))!)],true,default);
            Check.Require(!Directory.Exists(At("old")) && await files.BinSizeAsync([],default)==2*bytes.Length,"Whole-folder custody lost a version");
            await db.PruneRecoveryAsync((await files.TrimBinAsync([],TimeProvider.System,db.AppSettings.TrimDays(SettingsParser.Load()),default)).Contains,default);
        }
        await using var reopened = await Db.OpenAsync(database,default);
        var engine = Engine(reopened);
        Task<(string Entry,string Path)?> Find(string id,string hash) => reopened.Observed.RecoveryAsync(id,hash,"",default);
        var copy = (await Find("old/a",remote.Hash!))!.Value;
        Check.Require(await Find("other",remote.Hash!)==null && await Find("old/a","other")==null,"Partial version matched");
        Check.Require(copy.Path == PathNames.Composed(nested) + "/a", "A descendant used the inventory path instead of its local parent name");
        var retained = Path.Combine(root,copy.Entry,nested,"a");
        async Task Download(string path,string id)
        {
            await reopened.Observed.ApplyRemoteAsync(pair.Id,[new(path,remote with { Id=id })],null,default);
            await engine.RunAsync([new(Op.Download,reopened.Pairs.Find(pair.Id,PathNames.Key(path))!)],true,default);
            Check.Require(reopened.Pairs.Find(pair.Id,PathNames.Key(path))?.Base?.RemoteId==id && File.ReadAllBytes(At(path)).SequenceEqual(bytes),"Arrival did not settle");
        }
        Check.Require(await files.TryRestore(pair,"unsafe",remote,null,(copy.Entry,"../outside"),provider.NewHash,()=>Task.FromResult(true),default)==null,
            "Traversal was accepted as a private candidate");
        using (File.Open(retained,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Check.Require(await files.TryRestore(pair,"busy",remote,null,copy,provider.NewHash,()=>Task.FromResult(true),default)==null,"Busy candidate was consumed");
        File.WriteAllText(At("occupied"),"keep");
        try { await files.TryRestore(pair,"occupied",remote,null,copy,provider.NewHash,()=>Task.FromResult(true),default); throw new InvalidDataException("Replaced an unexpected occupant"); }
        catch (ChangedUnderneathException) { }
        Check.Require(File.ReadAllText(At("occupied"))=="keep" && File.Exists(retained),"Target change consumed the copy");
        await QueuedRestore(reopened, pair, engine, files, provider, remote, retained);
        var admitted = false;
        provider.AdmitRestore = _ => { admitted = true; return Task.CompletedTask; };
        await Download("new/a","old/a");
        Check.Require(admitted,"Restore bypassed transfer admission");
        provider.AdmitRestore = null;
        Check.Require(provider.Downloads==0 && files.Read(pair,"new/a")!.FileId==original && !File.Exists(retained),"Hit wrote a second payload");
        var sibling = (await Find("old/b",remote.Hash!))!.Value;
        var bad = Path.Combine(root,sibling.Entry,sibling.Path);
        File.WriteAllBytes(bad,[3,2,1]);
        await Download("new/b","old/b");
        Check.Require(provider.Downloads==1 && File.Exists(bad),"Corrupt sibling did not fall back safely");
        await Download("again","old/a");
        Check.Require(provider.Downloads==2,"A consumed copy was reused");
        await reopened.Observed.ApplyRemoteAsync(pair.Id,[new("again",null)],null,default);
        await engine.RunAsync([new(Op.DeleteLocal,reopened.Pairs.Find(pair.Id,PathNames.Key("again"))!)],true,default);
        var first = (await Find("old/a",remote.Hash!))!.Value;
        var next = await reopened.Observed.RecoveryAsync("old/a",remote.Hash!,first.Entry,default);
        Check.Require(next != null && next.Value.Entry != first.Entry,"Repeated removals lost a version");
        await Download("again","old/a");
        Check.Require(provider.Downloads==2,"A stale copy hid a usable later candidate");
        var extra = At("unrecorded"); File.WriteAllBytes(extra,bytes);
        var extraCopy = (await files.Recycle(pair,"unrecorded",files.Read(pair,"unrecorded")!,default))!.Value;
        Check.Require(File.Exists(Path.Combine(root,extraCopy.Entry,extraCopy.Path)) && await Find("unrecorded",remote.Hash!)==null,
            "An interruption before record lost custody or invented a hint");
        var installed = await files.TryRestore(pair,"installed",remote,null,extraCopy,provider.NewHash,()=>Task.FromResult(true),default);
        Check.Require(installed != null && files.Read(pair,"installed")==installed.Value.Facts && reopened.Pairs.Find(pair.Id,PathNames.Key("installed"))==null,
            "A published file was not observable before its store commit");
        Directory.SetLastWriteTimeUtc(Path.Combine(root,sibling.Entry), DateTime.UtcNow.AddDays(-2));
        Check.Require((await files.TrimBinAsync([], TimeProvider.System, int.MaxValue, default)).Contains(sibling.Entry),
            "A long retention overflowed or lost a recent entry");
        await reopened.PruneRecoveryAsync((await files.TrimBinAsync([], TimeProvider.System, 1, default)).Contains, default);
        Check.Require(await Find("old/b",remote.Hash!)==null && !File.Exists(bad),"Expired entry or its hint survived startup");
        await reopened.Observed.ApplyRemoteAsync(pair.Id,[new("again",null)],null,default);
        await engine.RunAsync([new(Op.DeleteLocal,reopened.Pairs.Find(pair.Id,PathNames.Key("again"))!)],true,default);
        Check.Require(await Find("old/a",remote.Hash!)!=null,"Single removal was not indexed");
        await EmptyListed(reopened,files,remote.Hash!);
    }

    private static async Task EmptyListed(Db db, ILocalFiles files, string hash)
    {
        var listed = await files.EmptyBin!([],null,default);
        var removed = await files.EmptyBin([],listed,default);
        await db.PruneRecoveryAsync(entry => !removed.Contains(entry),default);
        Check.Require(listed.Count != 0 && removed.SetEquals(listed) && await files.BinSizeAsync([],default)==0,"Empty retained a listed entry or a file");
        // A restore leaves its entry folder empty; that folder and its hint stay until the startup trim.
        for (var hint = await db.Observed.RecoveryAsync("old/a",hash,"",default); hint is {} copy; hint = await db.Observed.RecoveryAsync("old/a",hash,copy.Entry,default))
            Check.Require(!listed.Contains(copy.Entry),"Empty retained the hint of a removed entry");
    }
}
