using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.Loop;

namespace SyncShark.Core.Tests.LocalFeed;

internal static class ForeignPlaceholderChecks
{
    [DllImport("cldapi.dll", ExactSpelling = true)]
    private static extern int CfConvertToPlaceholder(SafeFileHandle handle, byte[] identity, int length, int flags, nint usn, nint overlapped);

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
        int fetches = 0;
        CloudFiles.Register(root, pair.Id);
        try
        {
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, _, at, length) => {
                Interlocked.Increment(ref fetches); CloudFiles.CfExecute(request, at, length, null);
            }, _ => {}, log);
            try
            {
                var bytes = new byte[Environment.SystemPageSize]; bytes[^1] = 1;
                foreach (var name in new[] { "neutral", "kept", "released", "cold" })
                {
                    var path = Path.Combine(root, name);
                    File.WriteAllBytes(path, bytes);
                    using (var h = LocalNative.Open(path, LocalNative.ReadData | LocalNative.WriteData, FileShare.ReadWrite))
                    {
                        byte[] blob = "other-provider"u8.ToArray();
                        const int markInSync = 1, dehydrate = 2; // cfapi.h CF_CONVERT_FLAGS
                        Marshal.ThrowExceptionForHR(CfConvertToPlaceholder(h, blob, blob.Length, markInSync | (name == "cold" ? dehydrate : 0), 0, 0));
                        if (name is "kept" or "released") CloudFiles.CfSetPinState(h, name == "kept");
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
                }
                Check.Require(Volatile.Read(ref fetches) == 0, "Foreign content was recalled");
            }
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
}
