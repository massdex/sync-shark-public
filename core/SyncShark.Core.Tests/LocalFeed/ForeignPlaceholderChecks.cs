using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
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
    private static async Task ResidentChecks(string root,PairDef pair,Db db,Actor actor,FakeDropbox account,PathScope scope,RepairChecks.Log log)
    {
        byte[] body=[1,2,3];
        const string matched="settled", added="added", alias="alias", single="single";
        string Full(string leaf)=>Path.Combine(root,leaf);
        using var read=db.Connect(); ItemRow Row(string p)=>read.Find(pair.Id,PathNames.Key(p))!;
        await using var volume=new VolumeFeed(Path.GetPathRoot(root)!,db.Observed,log);
        Task<SyncShark.Core.Loop.RepairResult> List()=>SyncShark.Core.Loop.Repair.RunAsync(pair,scope,volume,db.Observed,account,false,null,log,default,true);
        const string folder="agreed-folder";
        Directory.CreateDirectory(Full(folder)); account.User.CreateFolder(pair.RemoteRoot+"/"+folder);
        var remote=account.User.Create(pair.RemoteRoot+"/"+matched,body);
        File.WriteAllBytes(Full(matched),[3,2,1]); File.SetLastWriteTimeUtc(Full(matched),DateTimeOffset.FromUnixTimeSeconds(remote.Modified).UtcDateTime);
        await List(); await actor.RunAsync([new(Op.Record,Row(matched))],true,default,true);
        await actor.RunAsync([new(Op.Record,Row(folder))],true,default); // Baseline from before folders received ticks.
        Check.Require(Row(folder).Base?.IsFolder==true && (await db.Observed.TakeDueAsync(pair.Id,long.MaxValue,int.MaxValue,default)).Rows.Count==0,"Folder was not settled before the upgrade Repair");
        await List(); var upgrade=(await db.Observed.TakeDueAsync(pair.Id,long.MaxValue,int.MaxValue,default)).Rows.Single();
        Check.Require(upgrade.Path==folder,"Repair did not nominate the existing folder");
        await actor.RunAsync([new(Op.Record,upgrade)],true,default,true);
        using(var h=LocalNative.Open(Full(folder),LocalNative.ReadAttributes,FileShare.ReadWrite))
        {
            CloudFiles.CfGetPlaceholderInfo(h,out var tick);
            Check.Require(tick && Row(folder).Base?.IsFolder==true,"Agreed folder did not receive an Explorer tick");
        }
        using(var h=LocalNative.Open(Full(matched),LocalNative.MarkAccess,FileShare.Read))
        {
            Check.Require(CloudFiles.CfGetPlaceholderInfo(h,out var synced).Version?.Rev==remote.Rev && synced,"First metadata agreement did not mark the file");
            CloudFiles.CfSetInSyncState(h,false);
        }
        await DeniedBadge(Full(matched),async ()=>
        {
            await List(); var work=await db.Observed.TakeDueAsync(pair.Id,long.MaxValue,int.MaxValue,default);
            await actor.RunAsync([new(Op.Record,work.Rows.Single())],true,default,true);
            Check.Require((await db.Observed.TakeDueAsync(pair.Id,long.MaxValue,int.MaxValue,default)).Rows.Count==0,"Denied badge scheduled a retry");
        },()=>Row(matched));
        File.WriteAllBytes(Full(added),body); IdentityPathsChecks.Link(Full(alias),Full(added));
        File.WriteAllBytes(Full(single),body); File.SetAttributes(Full(single),FileAttributes.ReadOnly);
        try
        {
            await List(); var due=await db.Observed.TakeDueAsync(pair.Id,long.MaxValue,int.MaxValue,default);
            Check.Require(due.Rows.Count==4,"Repair lost a nomination or an ordinary local arrival");
            await actor.RunAsync(due.Rows.Select(r=>new Step(r.Base==null?Op.Upload:Op.Record,r)).ToArray(),true,default,true);
            foreach(var p in new[]{added,alias})
            {
                using var bytes=account.OpenRevision(Row(p).Base!.RemoteRev!); using var copy=new MemoryStream(); bytes.CopyTo(copy);
                Check.Require(copy.ToArray().SequenceEqual(body) && !LocalStat.Read(Full(p))!.Cloud.HasFlag(FileAttributes.ReparsePoint),"Shared file marked or transfer lost");
            }
            using(var h=LocalNative.Open(Full(single),LocalNative.ReadAttributes,FileShare.ReadWrite))
                Check.Require(CloudFiles.CfGetPlaceholderInfo(h,out var tick).Version?.Rev==Row(single).Base?.RemoteRev && tick,"Read-only upload was not marked");
            using(var h=LocalNative.Open(Full(matched),LocalNative.ReadAttributes,FileShare.ReadWrite))
                Check.Require(CloudFiles.CfGetPlaceholderInfo(h,out var synced).Version?.Rev==remote.Rev && synced,"Settled metadata did not mark the resident file");
            Check.Require((await List()).MarkedDirty==0,"Unchanged Repair scheduled badge work");
        }
        finally { File.SetAttributes(Full(single),File.GetAttributes(Full(single)) & ~FileAttributes.ReadOnly); }
        using(var edit=File.Open(Full(matched),FileMode.Open,FileAccess.Write,FileShare.Read)) edit.Write(body);
        using var held=LocalNative.Open(Full(matched),LocalNative.ReadAttributes,FileShare.ReadWrite);
        CloudFiles.CfGetPlaceholderInfo(held,out var stillSynced); Check.Require(!stillSynced,"Local edit retained the tick");
    }
    public static async Task Run()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(root, nameof(ForeignPlaceholderChecks))) return;
        var account = new FakeDropbox(TimeProvider.System);
        var pair = (await RepairChecks.Bound(root, account)) with { Id = Guid.NewGuid().ToString("N") };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        using var read = db.Connect();
        ItemRow Row(string name) => read.Find(pair.Id, PathNames.Key(name))!;
        var scope = new PathScope(pair, DriveType.Fixed);
        var log = new RepairChecks.Log();
        var actor = new Actor(pair, () => scope, db.Observed, db.Base, account, account, SettingsParser.Load(), log, TimeProvider.System, () => {});
        async Task AgreementCheck(string name,string path,byte[] bytes)
        {
            using (var h=LocalNative.Open(path,LocalNative.MarkAccess,FileShare.ReadWrite)) CloudFiles.CfSetInSyncState(h,false);
            var facts=LocalStat.Read(path,out var nominated,true);
            Check.Require(nominated,"Unticked resident foreign file was not nominated");
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,facts)],null,default);
            var other=(byte[])bytes.Clone(); other[0]^=1;
            var remotePath=pair.RemoteRoot+"/"+name;
            var different=account.User.Create(remotePath,other);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(name,different)],null,default);
            var input=new DecideInput(Row(name),pair.FirstSyncPolicy,false,DateTimeOffset.UtcNow,null,false,null,account.Clock,SettingsParser.Load().CaseRenameSuffix);
            var prepared=(await actor.PrepareAsync([Decider.For(input)],default)).Single();
            input=input with {LocalHash=prepared.LocalHash};
            Check.Require(Decider.For(input).Op is Op.Upload or Op.Download,"Differing bytes were accepted as agreed");
            using (var h=LocalNative.Open(path,LocalNative.ReadAttributes,FileShare.ReadWrite))
                Check.Require(CloudFiles.CfGetPlaceholderInfo(h,out var tick).Version==null && !tick,"Disagreement changed the foreign badge");
            var equal=account.User.Edit(remotePath,bytes);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(name,equal)],null,default);
            var agree=Decider.For(input with {Row=Row(name)});
            Check.Require(agree.Op==Op.Record,"Matching bytes did not settle");
            await actor.RunAsync([agree],true,default,true);
            using var marked=LocalNative.Open(path,LocalNative.ReadAttributes,FileShare.ReadWrite);
            Check.Require(CloudFiles.CfGetPlaceholderInfo(marked,out var synced)==((equal.Rev,equal.Hash,equal.Size),bytes.LongLength) && synced,"Agreement did not mark the resident revision");
            LocalStat.Read(path,out nominated,true);
            Check.Require(!nominated,"Repeat observation nominated the agreed file");
        }
        int fetches = 0;
        CloudFiles.Register(pair);
        try
        {
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, _, at, length) => {
                Interlocked.Increment(ref fetches); CloudFiles.CfExecute(request, at, length, null);
            }, _ => {}, log);
            try
            {
                using (var h=LocalNative.Open(root,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite))
                {
                    CloudFiles.CfSetInSyncState(h,false);
                    using var stop=new CancellationTokenSource();
                    var runLog=new RepairChecks.Log(line=>{ if(line.StartsWith("Wait"+LogLine.FieldSeparator,StringComparison.Ordinal)) stop.Cancel(); });
                    await using var volume=new VolumeFeed(Path.GetPathRoot(root)!,db.Observed,runLog);
                    SyncShark.Core.Loop.PairLoop? loop=null;
                    loop=new(pair,db,volume,()=>(account,account),SettingsParser.Load(),runLog,TimeProvider.System,
                        ()=>(true,CloudFiles.Binding(root,pair.Id)),(_,_)=>Task.CompletedTask,()=>{ if(loop!.Status.LastRepairEnd!=null) stop.Cancel(); });
                    try { await loop.RunAsync(stop.Token); } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
                    CloudFiles.CfGetPlaceholderInfo(h,out var synced);
                    Check.Require(loop.Status.LastRepairEnd!=null && synced,"Agreeing full Repair did not mark the connected root in sync");
                }
                await ResidentChecks(root,pair,db,actor,account,scope,log);
                var bytes = new byte[Environment.SystemPageSize]; bytes[^1] = 1;
                foreach (var name in new[] { "neutral", "kept", "released", "cold", "agreement" })
                {
                    var path = Path.Combine(root, name);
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
                    await foreach (var batch in LocalWalk.WalkAsync(root, pair.Roots!, scope, null, default))
                    {
                        seen |= batch.Seen.Contains(new LocalSeen(name, stat)); skipped |= batch.Skipped.Contains((name, false));
                    }
                    if (name == "cold") { Check.Require(skipped && !seen && stat.Size < 0, "Cold foreign file admitted"); continue; }
                    Check.Require(seen && !skipped && stat.Size == bytes.Length && stat.Cloud == default, name + ": resident file skipped or managed");
                    if (name == "agreement")
                    {
                        await AgreementCheck(name,path,bytes);
                        continue;
                    }
                    byte[] edit = (byte[])bytes.Clone(); edit[0] = 2;
                    using (var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read)) writer.Write(edit);
                    await db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(path))], null, default);
                    await actor.RunAsync([new(Op.Upload, Row(name))], true, default, true);
                    var row = Row(name);
                    Check.Require(row.Base?.RemoteRev != null && row.LastError == null, name + ": edit not uploaded");
                    using var uploaded = account.OpenRevision(row.Base!.RemoteRev!);
                    using var copy = new MemoryStream(); uploaded.CopyTo(copy);
                    Check.Require(copy.ToArray().SequenceEqual(edit), name + ": upload changed bytes");
                    using (var h = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite))
                        Check.Require(CloudFiles.CfGetPlaceholderInfo(h) == (null, edit.LongLength), name + ": foreign file released or adopted");
                    var remote = account.User.Edit(pair.RemoteRoot + "/" + name, bytes);
                    await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
                    await actor.RunAsync([new(Op.Download, Row(name))], true, default, true);
                    Check.Require(Row(name).Base?.RemoteRev == remote.Rev && Row(name).LastError == null && File.ReadAllBytes(path).SequenceEqual(bytes), name + ": remote edit not downloaded");
                    using var installed=LocalNative.Open(path,LocalNative.ReadAttributes,FileShare.ReadWrite);
                    Check.Require(CloudFiles.CfGetPlaceholderInfo(installed,out var synced).Version?.Rev==remote.Rev && synced,"Verified download did not mark the installed revision");
                }
                Check.Require(Volatile.Read(ref fetches) == 0, "Foreign content was recalled");
            }
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
}
