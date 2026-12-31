using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>What the status card is told while an operation runs: the operation, its item, whether that is a folder, and why.</summary>
internal static class ActivityFactsCheck
{
    public static async Task Run()
    {
        using var pc = new PcUser();
        FirstSyncRange fresh = new("fresh", FirstRunPolicy.NewestWins, OneSidePolicy.MatchExactly, Scanned: true);
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName) with { Rules = new([], [], FirstSyncs: [fresh]) };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var provider = new ActorChecks.Provider { CreateParent = Outcome.Done };
        var files = new LocalWrites { RecoveryRoot = pc.At("recovery") };
        var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, files, provider, provider, SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
        string Full(string name) => Path.Combine(pair.LocalRoot, name);
        ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;

        var wrong = new List<string>();

        // An item on both sides that is synced, or one that only the PC has.
        async Task<ItemRow> Item(string name, bool synced = true)
        {
            var folder = !name.EndsWith(".txt", StringComparison.Ordinal);
            if (folder) Directory.CreateDirectory(Full(name)); else File.WriteAllText(Full(name), name);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Full(name)))], null, default);
            if (synced) await db.Base.RecordAsync(pair.Id, [new(Row(name), RecordKind.Synced, Row(name).Local, new(folder, "id-" + name, folder ? null : "rev", folder ? null : "hash", Row(name).Local!.Size, 1), null, null, 0)], default);
            return Row(name);
        }
        async Task Shows(PairActivityInfo expected, Func<Task> work)
        {
            var seen = new List<PairActivityInfo>(); var before = PairActivitySlot.Current.Value;
            PairActivitySlot slot = null!;
            PairActivitySlot.Current.Value = slot = new(() => { if (slot.Operation is { } now && !seen.Contains(now)) seen.Add(now); });
            try { await work(); }
            finally { PairActivitySlot.Current.Value = before; }
            if (!seen.Contains(expected)) wrong.Add($"Expected {expected} because of \"{expected.Reason}\", folder {expected.IsFolder}; shown: {string.Join(" | ", seen.Select(s => $"{s}, \"{s.Reason}\", {s.IsFolder}"))}");
        }
        Task Act(Op op, ItemRow row, string? target = null) => actor.RunAsync([new(op, row, target)], true, default);

        var file = await Item("file.txt");
        await Shows(new(PairActivityKind.ReadFile, Side.Local, ReadPath: "file.txt") { Reason = Text.Get(TextKey.ReasonHash) }, () => actor.PrepareAsync([new(Op.NeedHash, file)], default));
        await Shows(new(PairActivityKind.ReadFile, Side.Remote, ReadPath: "file.txt") { Reason = Text.Get(TextKey.ReasonDeletion) }, () => actor.PrepareAsync([new(Op.NeedDeletion, file)], default));
        await Shows(new(PairActivityKind.Move, Side.Local, Side.Local, "file.txt", "moved.txt") { IsFolder = false, Reason = Text.Get(TextKey.ReasonChangedRemote) }, () => Act(Op.MoveLocal, file, "moved.txt"));
        await Shows(new(PairActivityKind.CreateFolder, WriteSide: Side.Remote, WritePath: "up", ItemCount: 1) { Reason = Text.Get(TextKey.ReasonParent) },
            async () => { await Item("up", synced: false); await Act(Op.CreateRemoteFolder, await Item("up/inner", synced: false)); });

        // What is sent to Dropbox in one request.
        await Shows(new(PairActivityKind.Move, Side.Remote, Side.Remote, "sent.txt", "new.txt", ItemCount: 1) { IsFolder = false, Reason = Text.Get(TextKey.ReasonChangedLocal) },
            async () => await Act(Op.MoveRemote, await Item("sent.txt"), "new.txt"));
        await Shows(new(PairActivityKind.Delete, WriteSide: Side.Remote, WritePath: "gone.txt", ItemCount: 1) { IsFolder = false }, async () => await Act(Op.DeleteRemote, await Without("gone.txt", Side.Local)));
        await Shows(new(PairActivityKind.CreateFolder, WriteSide: Side.Remote, WritePath: "made", ItemCount: 1), async () => await Act(Op.CreateRemoteFolder, await Item("made", synced: false)));

        // A folder goes as a whole on either side, or empty after its items.
        await Shows(new(PairActivityKind.Delete, WriteSide: Side.Local, WritePath: "whole") { IsFolder = true }, async () => await Act(Op.DeleteLocal, await Without("whole", Side.Remote)));
        await Shows(new(PairActivityKind.Delete, WriteSide: Side.Remote, WritePath: "there") { IsFolder = true }, async () => await Act(Op.DeleteRemote, await Without("there", Side.Local)));
        await Shows(new(PairActivityKind.Delete, WriteSide: Side.Local, WritePath: "fresh") { IsFolder = true }, async () => await Act(Op.DeleteLocal, await Item("fresh", synced: false)));

        // A file that comes back from the bin is named by its place in the pair, not by the copy in the bin.
        byte[] bytes = [1, 2, 3];
        using var digest = provider.NewHash(); digest.Append(bytes);
        var remote = new RemoteFacts(false, "id-back", "rev", digest.Finish(), bytes.Length, 1);
        File.WriteAllBytes(Full("old.bin"), bytes);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("old.bin", LocalStat.Read(Full("old.bin")))], null, default);
        await db.Base.RecordAsync(pair.Id, [new(Row("old.bin"), RecordKind.Synced, Row("old.bin").Local, remote, null, null, 0)], default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("old.bin", null)], null, default);
        await Act(Op.DeleteLocal, Row("old.bin"));
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("back.bin", remote)], null, default);
        await Shows(new(PairActivityKind.Move, WriteSide: Side.Local, WritePath: "back.bin", FileSize: bytes.Length) { Reason = "Restore from the private recovery bin" }, () => Act(Op.Download, Row("back.bin")));
        Check.Require(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
        Check.Require(provider.Downloads == 0 && File.ReadAllBytes(Full("back.bin")).SequenceEqual(bytes), "The file did not come from the bin");

        // A synced item that one side has lost.
        async Task<ItemRow> Without(string name, Side side)
        {
            await Item(name);
            if (side == Side.Remote) await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, null)], null, default);
            else
            {
                if (Directory.Exists(Full(name))) Directory.Delete(Full(name)); else File.Delete(Full(name));
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, null)], null, default);
            }
            return Row(name);
        }
    }
}
