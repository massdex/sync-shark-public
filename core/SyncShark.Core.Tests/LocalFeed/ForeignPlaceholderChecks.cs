using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Loop;

namespace SyncShark.Core.Tests.LocalFeed;

internal static class ForeignPlaceholderChecks
{
    [DllImport("cldapi.dll", ExactSpelling = true)]
    private static extern int CfConvertToPlaceholder(SafeFileHandle handle, byte[] identity, int length, int flags, nint usn, nint overlapped);

    private static async Task DeniedBadge(string path,Func<Task> repair,Func<ItemRow> row)
    {
        var before=row(); var bytes=File.ReadAllBytes(path); var file=new FileInfo(path);
        using var restore=new FileStream(LocalNative.Open(path,(uint)(FileSystemRights.ReadPermissions|FileSystemRights.ChangePermissions),FileShare.ReadWrite|FileShare.Delete),FileAccess.Read);
        var original=new FileSecurity(); var denied=file.GetAccessControl();
        original.SetSecurityDescriptorBinaryForm(denied.GetSecurityDescriptorBinaryForm(),AccessControlSections.Access);
        // OWNER RIGHTS suppresses the owner's implicit WRITE_DAC; the pre-opened handle can restore the ACL.
        denied.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WinCreatorOwnerRightsSid,null),FileSystemRights.ChangePermissions,AccessControlType.Deny));
        try
        {
            file.SetAccessControl(denied);
            await repair();
            using var h=LocalNative.Open(path,LocalNative.ReadAttributes,FileShare.ReadWrite); CloudFiles.CfGetPlaceholderInfo(h,out var synced);
            Check.Require(row()==before && row().LastError==null && File.ReadAllBytes(path).SequenceEqual(bytes) && !synced,
                "A denied Explorer mark changed settled facts, file contents or item status");
        }
        finally { restore.SetAccessControl(original); }
    }
    /// <summary>One registered pair with its store, its account and the actor that marks its files.</summary>
    private sealed record Fixture(PairDef Pair, Db Db, Actor Actor, FakeDropbox Account, PathScope Scope, RepairChecks.Log Log)
    {
        internal string Root => Pair.LocalRoot;
        internal string Full(string leaf) => Path.Combine(Root, leaf);
        internal ItemRow Row(string name) => Db.Pairs.Find(Pair.Id, PathNames.Key(name))!;
        internal IReadOnlyList<ItemRow> Due() => DueBatch.Read(Db, Pair.Id, long.MaxValue, int.MaxValue, default).Batch.Rows;
        internal Task Act(Op op, ItemRow row, bool nominate = true) => Actor.RunAsync([new(op, row)], true, default, nominate);
        internal async Task<SyncShark.Core.Loop.RepairResult> List()
        {
            await using var volume = new VolumeFeed(Path.GetPathRoot(Root)!, Db.Observed, Log);
            return await SyncShark.Core.Loop.Repair.RunAsync(Pair, volume, Db.Observed, Account, false, null, Log, default, true,
                stillLinked: () => CloudFiles.Binding(Root, Pair.Id) == true);
        }
        internal bool Ticked(string leaf, out string? rev)
        {
            using var h = LocalNative.Open(Full(leaf), LocalNative.ReadAttributes, FileShare.ReadWrite);
            rev = CloudFiles.CfGetPlaceholderInfo(h, out var synced).Version?.Rev;
            return synced;
        }
    }

    private static readonly byte[] Body = [1, 2, 3];
    private static async Task ResidentChecks(Fixture f)
    {
        const string folder="agreed-folder", matched="settled";
        Directory.CreateDirectory(f.Full(folder)); f.Account.User.CreateFolder(f.Pair.RemoteRoot+"/"+folder);
        var remote=f.Account.User.Create(f.Pair.RemoteRoot+"/"+matched,Body);
        File.WriteAllBytes(f.Full(matched),[3,2,1]); File.SetLastWriteTimeUtc(f.Full(matched),DateTimeOffset.FromUnixTimeSeconds(remote.Modified).UtcDateTime);
        await f.List(); await f.Act(Op.Record,f.Row(matched));
        await FolderTick(f,folder);
        using(var h=LocalNative.Open(f.Full(matched),LocalNative.MarkAccess,FileShare.Read))
        {
            Check.Require(CloudFiles.CfGetPlaceholderInfo(h,out var synced).Version?.Rev==remote.Rev && synced,"First metadata agreement did not mark the file");
            CloudFiles.CfSetInSyncState(h,false);
        }
        await DeniedBadge(f.Full(matched),async ()=>
        {
            await f.List(); await f.Act(Op.Record,f.Due().Single());
            Check.Require(f.Due().Count==0,"Denied badge scheduled a retry");
        },()=>f.Row(matched));
        await ArrivalMarks(f);
        Check.Require(f.Ticked(matched,out var rev) && rev==remote.Rev,"Settled metadata did not mark the resident file");
        using(var edit=File.Open(f.Full(matched),FileMode.Open,FileAccess.Write,FileShare.Read)) edit.Write(Body);
        Check.Require(!f.Ticked(matched,out _),"Local edit retained the tick");
    }
    // A folder and its files settle in one batch: each gets its record and its tick. A file that changed after it was read is refused its tick only.
    private static async Task MatchesTicked(Fixture f)
    {
        const string folder="together";
        var files=Enumerable.Range(0,20).Select(i=>folder+"/file"+i).ToArray(); var changed=files[..2];
        Directory.CreateDirectory(f.Full(folder)); f.Account.User.CreateFolder(f.Pair.RemoteRoot+"/"+folder);
        foreach(var p in files)
        {
            var remote=f.Account.User.Create(f.Pair.RemoteRoot+"/"+p,Body);
            File.WriteAllBytes(f.Full(p),Body); File.SetLastWriteTimeUtc(f.Full(p),DateTimeOffset.FromUnixTimeSeconds(remote.Modified).UtcDateTime);
        }
        await f.List();
        var steps=files.Prepend(folder).Select(p=>new Step(Op.Record,f.Row(p))).ToArray();
        foreach(var p in changed) File.AppendAllText(f.Full(p),"later");
        var lines=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var actor=new Actor(f.Pair,()=>f.Scope,f.Db.Observed,f.Db.Base,Convergence.PcUser.Device(),f.Account,f.Account,SettingsParser.Load(),f.Log,TimeProvider.System,()=>{},
            new RepairChecks.Log(lines.Enqueue));
        await actor.RunAsync(steps,true,default,true);
        Check.Require(files.Prepend(folder).All(p=>f.Row(p) is {Base:not null,LastError:null,Tries:0}),"A matching item was not recorded");
        Check.Require(f.Ticked(folder,out _) && files.Except(changed).All(p=>f.Ticked(p,out var rev) && rev==f.Row(p).Base!.RemoteRev),"A matching item got no tick beside a refused one");
        Check.Require(changed.All(p=>!LocalStat.Read(f.Full(p))!.Cloud.HasFlag(FileAttributes.ReparsePoint)),"A file that changed after it was read was ticked");
        Check.Require(lines.Select(RunEvent.Parse).ToArray() is [{What:"Badge",Outcome:"Failed",Detail:var detail}] &&
            changed.Any(p=>detail.StartsWith(f.Pair.Id+" "+Text.Get(TextKey.NoticeGroupNotDone,(TextArg.Count,changed.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),(TextArg.Reason,p))+"; "+nameof(ChangedUnderneathException)+": ",StringComparison.Ordinal)),
            "Two refused ticks of one kind are not one line with their number and cause: "+string.Join("|",lines));
    }
    private static async Task FolderTick(Fixture f,string folder)
    {
        await f.Act(Op.Record,f.Row(folder),nominate:false); // Baseline from before folders received ticks.
        Check.Require(f.Row(folder).Base?.IsFolder==true && f.Due().Count==0,"Folder was not settled before the upgrade Repair");
        await f.List(); var upgrade=f.Due().Single();
        Check.Require(upgrade.Path==folder,"Repair did not nominate the existing folder");
        await f.Act(Op.Record,upgrade);
        Check.Require(f.Ticked(folder,out _) && f.Row(folder).Base?.IsFolder==true,"Agreed folder did not receive an Explorer tick");
    }
    private static async Task ArrivalMarks(Fixture f)
    {
        const string added="added", alias="alias", single="single";
        File.WriteAllBytes(f.Full(added),Body); IdentityPathsChecks.Link(f.Full(alias),f.Full(added));
        File.WriteAllBytes(f.Full(single),Body); File.SetAttributes(f.Full(single),FileAttributes.ReadOnly);
        try
        {
            await f.List(); var due=f.Due();
            Check.Require(due.Count==4,"Repair lost a nomination or an ordinary local arrival");
            await f.Actor.RunAsync(due.Select(r=>new Step(r.Base==null?Op.Upload:Op.Record,r)).ToArray(),true,default,true);
            foreach(var p in new[]{added,alias})
            {
                using var bytes=f.Account.OpenRevision(f.Row(p).Base!.RemoteRev!); using var copy=new MemoryStream(); bytes.CopyTo(copy);
                Check.Require(copy.ToArray().SequenceEqual(Body) && !LocalStat.Read(f.Full(p))!.Cloud.HasFlag(FileAttributes.ReparsePoint),"Shared file marked or transfer lost");
            }
            Check.Require(f.Ticked(single,out var rev) && rev==f.Row(single).Base?.RemoteRev,"Read-only upload was not marked");
            Check.Require((await f.List()).Dirtied==0,"Unchanged Repair scheduled badge work");
        }
        finally { File.SetAttributes(f.Full(single),File.GetAttributes(f.Full(single)) & ~FileAttributes.ReadOnly); }
    }

    /// <summary>Runs the checks.</summary>
    public static async Task Run()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(root, nameof(ForeignPlaceholderChecks))) return;
        var account = new FakeDropbox(TimeProvider.System);
        var pair = (await RepairChecks.Bound(root, account)) with { Id = Guid.NewGuid().ToString("N") };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var scope = new PathScope(pair, DriveType.Fixed);
        var log = new RepairChecks.Log();
        var actor = new Actor(pair, () => scope, db.Observed, db.Base,Convergence.PcUser.Device(), account, account, SettingsParser.Load(), log, TimeProvider.System, () => {});
        var f = new Fixture(pair, db, actor, account, scope, log);
        int fetches = 0;
        CloudFiles.Register(pair);
        try
        {
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, _, at, length) => {
                Interlocked.Increment(ref fetches); CloudFiles.CfExecute(request, at, length, null);
            }, _ => {}, log);
            try
            {
                await ConnectedRootMark(f);
                await ResidentChecks(f);
                await MatchesTicked(f);
                foreach (var name in new[] { "neutral", "kept", "released", "cold", "agreement" }) await ForeignFile(f, name);
                Check.Require(Volatile.Read(ref fetches) == 0, "Foreign content was recalled");
            }
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }

    private static async Task ConnectedRootMark(Fixture f)
    {
        using var h=LocalNative.Open(f.Root,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite);
        CloudFiles.CfSetInSyncState(h,false);
        using var stop=new CancellationTokenSource();
        var runLog=new RepairChecks.Log(line=>{ if(line.StartsWith("Wait"+LogLine.FieldSeparator,StringComparison.Ordinal)) stop.Cancel(); });
        await using var volume=new VolumeFeed(Path.GetPathRoot(f.Root)!,f.Db.Observed,runLog);
        SyncShark.Core.Loop.PairLoop? loop=null;
        loop=new(f.Pair,f.Db,volume,Convergence.PcUser.Device(),_=>new((f.Account,f.Account)),SettingsParser.Load(),runLog,TimeProvider.System,
            ()=>(true,CloudFiles.Binding(f.Root,f.Pair.Id)),(_,_)=>Task.CompletedTask,()=>{ if(loop!.Status.LastRepairEnd!=null) stop.Cancel(); });
        try { await loop.RunAsync(stop.Token); } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        CloudFiles.CfGetPlaceholderInfo(h,out var synced);
        Check.Require(loop.Status.LastRepairEnd!=null && synced,"Agreeing full Repair did not mark the connected root in sync");
    }

    private static async Task ForeignFile(Fixture f, string name)
    {
        var bytes = new byte[Environment.SystemPageSize]; bytes[^1] = 1;
        var path = f.Full(name);
        File.WriteAllBytes(path, bytes);
        using (var h = LocalNative.Open(path, LocalNative.ReadData | LocalNative.WriteData, FileShare.ReadWrite))
        {
            byte[] blob = "other-provider"u8.ToArray();
            const int markInSync = 1, dehydrate = 2; // cfapi.h CF_CONVERT_FLAGS
            Marshal.ThrowExceptionForHR(CfConvertToPlaceholder(h, blob, blob.Length, markInSync | (name == "cold" ? dehydrate : 0), 0, 0));
            if (name is "kept" or "released") CloudFiles.CfSetPinState(h, name == "kept" ? PinState.Pinned : PinState.Unpinned);
            var info = CloudFiles.CfGetPlaceholderInfo(h);
            Check.Require(info.Version == null && info.OnDiskBytes == (name == "cold" ? 0 : bytes.Length), name + ": wrong fixture residency");
        }
        var stat = LocalStat.Read(path)!;
        bool seen = false, skipped = false;
        await foreach (var batch in LocalWalk.WalkAsync(f.Root, f.Pair.Roots!, f.Scope, null, default))
        {
            seen |= batch.Seen.Contains(new LocalSeen(name, stat)); skipped |= batch.Seen.Any(row => row.Path == name && row.Facts?.SkipReason == TextKey.SkipOnlineOnly);
        }
        if (name == "cold") { Check.Require(skipped && !seen && stat.Size < 0, "Cold foreign file admitted"); return; }
        Check.Require(seen && !skipped && stat.Size == bytes.Length && stat.Cloud == default, name + ": resident file skipped or managed");
        await (name == "agreement" ? AgreementCheck(f, name, bytes) : EditBothWays(f, name, bytes));
    }

    private static async Task EditBothWays(Fixture f, string name, byte[] bytes)
    {
        var path = f.Full(name);
        byte[] edit = (byte[])bytes.Clone(); edit[0] = 2;
        using (var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read)) writer.Write(edit);
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new(name, LocalStat.Read(path))], null, default);
        await f.Act(Op.Upload, f.Row(name));
        var row = f.Row(name);
        Check.Require(row.Base?.RemoteRev != null && row.LastError == null, name + ": edit not uploaded");
        using var uploaded = f.Account.OpenRevision(row.Base!.RemoteRev!);
        using var copy = new MemoryStream(); uploaded.CopyTo(copy);
        Check.Require(copy.ToArray().SequenceEqual(edit), name + ": upload changed bytes");
        using (var h = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite))
            Check.Require(CloudFiles.CfGetPlaceholderInfo(h) == (null, edit.LongLength), name + ": foreign file released or adopted");
        var remote = f.Account.User.Edit(f.Pair.RemoteRoot + "/" + name, bytes);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new(name, remote)], null, default);
        await f.Act(Op.Download, f.Row(name));
        Check.Require(f.Row(name).Base?.RemoteRev == remote.Rev && f.Row(name).LastError == null && File.ReadAllBytes(path).SequenceEqual(bytes), name + ": remote edit not downloaded");
        Check.Require(f.Ticked(name, out var rev) && rev == remote.Rev, "Verified download did not mark the installed revision");
    }

    private static async Task AgreementCheck(Fixture f, string name, byte[] bytes)
    {
        var path=f.Full(name);
        using (var h=LocalNative.Open(path,LocalNative.MarkAccess,FileShare.ReadWrite)) CloudFiles.CfSetInSyncState(h,false);
        var facts=LocalStat.Read(path,out var nominated,true);
        Check.Require(nominated,"Unticked resident foreign file was not nominated");
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id,[new(name,facts)],null,default);
        var other=(byte[])bytes.Clone(); other[0]^=1;
        var remotePath=f.Pair.RemoteRoot+"/"+name;
        var different=f.Account.User.Create(remotePath,other);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id,[new(name,different)],null,default);
        var input=new DecideInput(f.Row(name),null,DateTimeOffset.UtcNow,null,false,null,f.Account.Clock,SettingsParser.Load().CaseRenameSuffix);
        var prepared=(await f.Actor.PrepareAsync([Decider.For(input)],default)).Single();
        input=input with {LocalHash=prepared.LocalHash};
        Check.Require(Decider.For(input).Op is Op.Upload or Op.Download,"Differing bytes were accepted as agreed");
        var equal=f.Account.User.Edit(remotePath,bytes);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id,[new(name,equal)],null,default);
        var agree=Decider.For(input with {Row=f.Row(name)});
        Check.Require(agree.Op==Op.Record,"Matching bytes did not settle");
        await f.Actor.RunAsync([agree],true,default,true);
        using var marked=LocalNative.Open(path,LocalNative.ReadAttributes,FileShare.ReadWrite);
        Check.Require(CloudFiles.CfGetPlaceholderInfo(marked,out var synced)==((equal.Rev,equal.Hash,equal.Size),bytes.LongLength) && synced,"Agreement did not mark the resident revision");
        LocalStat.Read(path,out nominated,true);
        Check.Require(!nominated,"Repeat observation nominated the agreed file");
    }
}
