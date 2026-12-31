using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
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
            Check.Require(!Directory.Exists(At("old")) && await files.BinSizeAsync([],root,default)==2*bytes.Length,"Whole-folder custody lost a version");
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
        var expiredReadOnly = await ReadOnlyEntries(files, pair, root, At);
        try
        {
            foreach (var entry in expiredReadOnly)
                Directory.SetLastWriteTimeUtc(entry, DateTime.UtcNow.AddDays(-31));
            var trimmed = await files.TrimBinAsync([], TimeProvider.System, reopened.AppSettings.TrimDays(SettingsParser.Load()), default);
            Check.Require(expiredReadOnly.All(entry => !trimmed.Contains(Path.GetFileName(entry)) && !Directory.Exists(entry)),
                "The 30 days left a read-only entry");
        }
        finally
        {
            ClearReadOnly(expiredReadOnly);
        }
        await reopened.Observed.ApplyRemoteAsync(pair.Id,[new("again",null)],null,default);
        await engine.RunAsync([new(Op.DeleteLocal,reopened.Pairs.Find(pair.Id,PathNames.Key("again"))!)],true,default);
        Check.Require(await Find("old/a",remote.Hash!)!=null,"Single removal was not indexed");
        var readOnly = await ReadOnlyEntries(files, pair, root, At);
        try
        {
            await EmptyListed(reopened,files,root,remote.Hash!,readOnly);
        }
        finally
        {
            ClearReadOnly(readOnly);
        }
        await ReadOnlyLinkStays();
        await CountIsLight(files, pair, root, At);
        await RestoreTellsAfter();
        await OnlyTheNamedBin();
        NamedByItsVolume();
        await WalkEndsWithItsWork();
        await Check.All(
            new(nameof(LimitTakesTheOldest),LimitTakesTheOldest),
            new(nameof(EquallyOldStay),EquallyOldStay),
            new(nameof(OlderOnesAreNotMeasured),OlderOnesAreNotMeasured),
            new(nameof(RoomBesideALook),RoomBesideALook),
            new(nameof(RoomBesideADeletion),RoomBesideADeletion));
    }

    // A count of the bin reports its bytes, and a cloud file costs it no more than another file.
    private static async Task CountIsLight(ILocalFiles files, PairDef pair, string root, Func<string,string> at)
    {
        Directory.CreateDirectory(at("counted"));
        File.WriteAllText(at("counted/file"),"one");
        var copy = (await files.Recycle(pair,"counted",files.Read(pair,"counted")!,default))!.Value;
        var binned = LocalWalkChecks.Pair(Path.Combine(root,copy.Entry,"counted")) with {Id=Guid.NewGuid().ToString("N")};
        CloudFiles.Register(binned); // Only a registered folder can hold a cloud file.
        try
        {
            Cost();
            var plain = Cost();
            using (var held = LocalNative.Open(Path.Combine(binned.LocalRoot,"file"),LocalNative.MarkAccess,FileShare.Read))
                CloudFiles.CfConvertToPlaceholder(held,("revision",new string('a',64),"one".Length),dehydrate: false);
            var cloud = Cost();
            Check.Require(cloud - plain < PlaceholderIdentity.MaxLength,$"A count asked a cloud file who it is: {cloud} bytes against {plain}");
        }
        finally
        {
            CloudFiles.Unregister(binned.Id);
        }
        var bytes = await files.BinSizeAsync([],root,default);
        Check.Require(bytes == "one".Length,$"A count of the bin reported {bytes} bytes");

        long Cost()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            RecycleBin.Visit([],root,null,null,true,default,null,null);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    // Two bins with an entry of the same name, as on a copied drive. The folder of the other bin lists, counts and removes nothing in this one.
    private static async Task OnlyTheNamedBin()
    {
        using var pc = new PcUser();
        var told = new List<(string Folder,long Bytes)>();
        var root = pc.At("recovery");
        ILocalFiles files = new LocalWrites
        {
            RecoveryRoot = root,
            BinMoved = (folder,bytes) => told.Add((folder,bytes))
        };
        Check.Require((await files.BinFoldersAsync([],default)).Count == 0,"A bin that does not exist was found");
        var entry = await Aged(pc,files,1,4);
        var other = pc.At("other");
        var listed = await files.EmptyBin!([],other,null,default);
        var removed = await files.EmptyBin([],other,new HashSet<string> { Path.Combine(root,entry) },default);
        Check.Require(listed.Count == 0 && removed.Count == 0 && File.Exists(Path.Combine(root,entry,"file")),"The folder of another bin reached an entry of this one");
        Check.Require(await files.BinSizeAsync([],other,default) == 0 && await files.BinSizeAsync([],root,default) == 4,"The count is not that of the named bin");
        removed = await files.EmptyBin([],root.ToUpperInvariant(),new HashSet<string> { Path.Combine(root,entry) },default);
        var found = await files.BinFoldersAsync([],default);
        Check.Require(removed.SetEquals([entry]) && found.SequenceEqual([root]) && told.SequenceEqual([(root,4),(root,-4)]),
            $"The named bin was not emptied, is gone, or its bytes were told for another: {string.Join(", ",told)}");
    }

    // The name of a bin holds its volume, never a drive letter that another drive can take over; only what is shown has the letter. No bin is opened.
    private static void NamedByItsVolume()
    {
        using var pc = new PcUser();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var own = ResourceNames.RecoveryRoot(home);
        using var heldHome = LocalNative.Open(home,LocalNative.ReadAttributes,FileShare.ReadWrite | FileShare.Delete);
        var homeVolume = Path.GetPathRoot(IdentityPaths.FinalPath(heldHome,volumeGuid: true))!;
        foreach (var folder in new[] { pc.Root, AppContext.BaseDirectory }) // Of these one may lie on another drive than the user's data.
        {
            using var held = LocalNative.Open(folder,LocalNative.ReadAttributes,FileShare.ReadWrite | FileShare.Delete);
            var volume = Path.GetPathRoot(IdentityPaths.FinalPath(held,volumeGuid: true))!;
            var bin = RecycleBin.Root(held,null);
            Check.Require(bin == (volume == homeVolume ? own : Path.Combine(volume,ResourceNames.VolumeBinPrefix + DriveImages.User.Value)),$"The bin beside the tests is named {bin}");
            var shown = RecycleBin.Shown(Path.Combine(volume,ResourceNames.VolumeBinPrefix + "user"));
            Check.Require(shown == Path.Combine(Path.GetPathRoot(folder)!,ResourceNames.VolumeBinPrefix + "user"),$"A bin on the drive of the tests is shown as {shown}");
        }
        foreach (var bin in new[] { own, Path.Combine(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\",ResourceNames.VolumeBinPrefix + "user") })
            Check.Require(RecycleBin.Shown(bin) == bin,$"The user's own bin, or one that nothing shows, is not shown by its name: {RecycleBin.Shown(bin)}");
    }

    // The number is told when the restore is over and has let its target folder go, so nothing about it can fail the restore.
    private static async Task RestoreTellsAfter()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var local = new LocalWrites { RecoveryRoot = pc.At("recovery") };
        ILocalFiles files = local;
        Directory.CreateDirectory(pc.At("pair/into"));
        File.WriteAllText(pc.At("pair/file"),"one");
        var copy = (await files.Recycle(pair,"file",files.Read(pair,"file")!,default))!.Value;
        (string? Bin,long Bytes,bool Over) told = default;
        local.BinMoved = (bin,bytes) => told = (bin,bytes,files.MayMoveStage(pair,"into"));
        var restored = await files.TryRestore(pair,"into/file",null,null,copy,null,() => Task.FromResult(true),default);
        Check.Require(restored != null && told == ((await files.BinFoldersAsync([],default)).Single(),-"one".Length,true),$"The restore told its size before it was over, or for another bin: {told}");
    }

    // The walk that measures a binned folder holds its entry until it ends, so an entry that is free again tells that it ended.
    private static async Task WalkEndsWithItsWork()
    {
        using var pc = new PcUser();
        using var work = new CancellationTokenSource();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var told = 0;
        ILocalFiles files = new LocalWrites
        {
            RecoveryRoot = pc.At("recovery"),
            BinMoved = (_,_) =>
            {
                Interlocked.Increment(ref told);
                work.Cancel();
            }
        };
        Directory.CreateDirectory(pc.At("pair/folder"));
        File.WriteAllText(pc.At("pair/folder/one"),"one");
        File.WriteAllText(pc.At("pair/folder/two"),"two");
        var copy = (await files.Recycle(pair,"folder",files.Read(pair,"folder")!,work.Token))!.Value;
        await Host.HostWaits.Until("the walk of the folder ended",() => Volatile.Read(ref told) != 0 && files.MayMoveStage(pair,pc.At("recovery/" + copy.Entry)));
        Check.Require(told == 1,$"The walk went on after its work had ended: {told} files");
    }

    // Counted from the newest, an entry goes once the newer ones alone fill the limit: the one that crosses it stays, and so does the newest.
    private static async Task LimitTakesTheOldest()
    {
        using var pc = new PcUser();
        var root = pc.At("recovery");
        var lines = new List<string>();
        long told = 0;
        var bins = new HashSet<string>();
        ILocalFiles files = new LocalWrites(new Loop.RepairChecks.Log(lines.Add))
        {
            RecoveryRoot = root,
            BinMoved = (bin,bytes) =>
            {
                told += bytes;
                bins.Add(bin);
            }
        };
        async Task Goes(long limit, string why, params string[] expected)
        {
            lines.Clear();
            var before = Directory.EnumerateDirectories(root).Select(Path.GetFileName).ToHashSet();
            var gone = await files.LimitBinAsync([],limit,default);
            var done = lines.Where(line => line.Contains(nameof(Outcome.Done),StringComparison.Ordinal)).ToArray();
            before.ExceptWith(Directory.EnumerateDirectories(root).Select(Path.GetFileName));
            Check.Require(gone.SetEquals(expected) && before.SetEquals(expected) && done.Length == expected.Length && done.Zip(expected).All(line => line.First.Contains(line.Second,StringComparison.Ordinal)),
                $"{why}: {gone.Count} were told and {before.Count} went of {expected.Length}, with the lines {string.Join(" | ",lines)}");
        }

        var third = await Aged(pc,files,3,4);
        await Aged(pc,files,1,4);
        var fourth = await Aged(pc,files,4,4);
        var second = await Aged(pc,files,2,4);
        var unfilled = Directory.CreateDirectory(Path.Combine(root,ResourceNames.NewId()));
        unfilled.LastWriteTimeUtc = DateTime.UnixEpoch.AddDays(-1);
        await Goes(16,"At the limit");
        await Goes(13,"The oldest entry crosses the limit");
        await Goes(12,"The newer three fill the limit",fourth);
        Check.Require(told == 12 && await files.BinSizeAsync([],root,default) == told && bins.SetEquals(await files.BinFoldersAsync([],default)),$"The size that was told is {told}, for {string.Join(", ",bins)}");
        fourth = await Aged(pc,files,4,4);
        using (File.Open(Path.Combine(root,third,"file"),FileMode.Open,FileAccess.Read,FileShare.Read))
            await Goes(4,"An entry that refuses stays and the next one goes",fourth,second);
        await Goes(4,"It is free again",third);
        await Goes(1,"The newest alone is larger than the limit");
    }

    // Nothing tells which of two equally old entries went in last, so neither goes for the other.
    private static async Task EquallyOldStay()
    {
        using var pc = new PcUser();
        ILocalFiles files = new LocalWrites { RecoveryRoot = pc.At("recovery") };
        await Aged(pc,files,1,4);
        await Aged(pc,files,1,4);
        var older = await Aged(pc,files,2,4);
        var gone = await files.LimitBinAsync([],4,default);
        Check.Require(gone.SetEquals([older]),$"Of two equally old entries and an older one, {gone.Count} went and not the older one alone");
    }

    // A folder that cannot be listed tells each look at it: the deletion is one, a measurement would be another.
    private static async Task OlderOnesAreNotMeasured()
    {
        using var pc = new PcUser();
        var lines = new List<string>();
        ILocalFiles files = new LocalWrites(new Loop.RepairChecks.Log(lines.Add)) { RecoveryRoot = pc.At("recovery") };
        await Aged(pc,files,1,4);
        Refuse(pc,await Aged(pc,files,2,4,"folder/file"));
        var gone = await files.LimitBinAsync([],4,default);
        var looks = lines.Count(line => line.Contains(nameof(UnauthorizedAccessException),StringComparison.Ordinal));
        Check.Require(gone.Count == 0 && looks == 1,$"An entry older than the one that crosses the limit was looked at {looks} times: {string.Join(" | ",lines)}");
    }

    // While the look is held, a full disk gets its room and a new entry arrives: the look has seen neither, and nothing goes for it.
    private static async Task RoomBesideALook()
    {
        using var pc = new PcUser();
        using var looking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string oldest = "";
        ILocalFiles files = new LocalWrites(new Loop.RepairChecks.Log(line =>
        {
            if (line.Contains(nameof(RecycleBin.MakeRoom),StringComparison.Ordinal)) return;
            looking.Set();
            release.Wait(Check.HangLimit);
        }))
        {
            RecoveryRoot = pc.At("recovery"),
            FreeSpace = () => (Directory.Exists(oldest) ? 0 : 10,1)
        };
        oldest = pc.At("recovery/" + await Aged(pc,files,3,4));
        await Aged(pc,files,2,4);
        Refuse(pc,await Aged(pc,files,1,4,"folder/file"));
        var limiting = files.LimitBinAsync([],4,default);
        try
        {
            await Host.HostWaits.Until("the look was held",() => looking.IsSet);
            var made = await Host.HostWaits.Comes("a full disk got its room beside the look",Task.Run(() => files.MakeRoom(LocalWalkChecks.Pair(pc.At("pair")),5,default)));
            Check.Require(made && !Directory.Exists(oldest),"The oldest entry did not make the room");
            await Aged(pc,files,0,4);
        }
        finally
        {
            release.Set();
        }
        var gone = await limiting;
        Check.Require(gone.Count == 0 && Directory.EnumerateDirectories(pc.At("recovery")).Count() == 3,$"{gone.Count} entries went after the room was made");
    }

    // An entry that is half deleted gives a full disk nothing yet, and would send it on to the entries that the limit keeps.
    private static async Task RoomBesideADeletion()
    {
        using var pc = new PcUser();
        using var deleting = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string oldest = "";
        var local = new LocalWrites
        {
            RecoveryRoot = pc.At("recovery"),
            FreeSpace = () =>
            {
                asked.Set();
                return (Directory.Exists(oldest) ? 0 : 10,1);
            }
        };
        ILocalFiles files = local;
        oldest = pc.At("recovery/" + await Aged(pc,files,3,4,"folder/file"));
        await Aged(pc,files,2,4);
        await Aged(pc,files,1,4);
        local.BinMoved = (_,_) =>
        {
            deleting.Set();
            release.Wait(Check.HangLimit);
        };
        var made = false;
        var room = new Thread(() => made = files.MakeRoom(LocalWalkChecks.Pair(pc.At("pair")),5,default)) { IsBackground = true };
        var limiting = files.LimitBinAsync([],8,default);
        try
        {
            await Host.HostWaits.Until("the deletion was held",() => deleting.IsSet);
            room.Start();
            await Host.HostWaits.Until("the full disk waited or was served",() => asked.IsSet && (!room.IsAlive || room.ThreadState.HasFlag(ThreadState.WaitSleepJoin)));
        }
        finally
        {
            release.Set();
        }
        var gone = await limiting;
        await Host.HostWaits.Until("the full disk was served",() => !room.IsAlive);
        var left = Directory.EnumerateDirectories(pc.At("recovery")).Count();
        Check.Require(made && gone.SetEquals([Path.GetFileName(oldest)]) && left == 2,$"Room was made: {made}, the limit took {gone.Count}, and {left} of the 2 entries it keeps are left");
    }

    // Puts a file of this many bytes into the bin, alone or in its folder, as an entry of this age in hours.
    private static async Task<string> Aged(PcUser pc, ILocalFiles files, int age, int bytes, string path = "file")
    {
        var file = pc.At("pair/" + path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file,new byte[bytes]);
        var pair = LocalWalkChecks.Pair(pc.At("pair"));
        var item = path.Split('/')[0];
        var entry = (await files.Recycle(pair,item,files.Read(pair,item)!,default))!.Value.Entry;
        Directory.SetLastWriteTimeUtc(pc.At("recovery/" + entry),DateTime.UnixEpoch.AddHours(-age));
        return entry;
    }

    // The folder in this entry can no longer be listed.
    private static void Refuse(PcUser pc, string entry) => pc.Block(pc.At("recovery/" + entry + "/folder"),new("Read",0,0,default));

    // A read-only link in a binned folder is all that is left of it: it stays, and what it points to is not touched.
    private static async Task ReadOnlyLinkStays()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        ILocalFiles files = new LocalWrites { RecoveryRoot = pc.At("recovery") };
        Directory.CreateDirectory(pc.At("pair/folder"));
        Directory.CreateDirectory(pc.At("target"));
        File.WriteAllText(pc.At("target/kept"),"keep");
        pc.Junction("","pair/folder/link","target");
        File.SetAttributes(pc.At("pair/folder/link"),File.GetAttributes(pc.At("pair/folder/link")) | FileAttributes.ReadOnly);
        var copy = (await files.Recycle(pair,"folder",files.Read(pair,"folder")!,default))!.Value;
        var link = pc.At("recovery/" + copy.Entry + "/folder/link");
        try
        {
            await files.EmptyBin!([],null,await files.EmptyBin([],null,null,default),default);
            throw new InvalidDataException("Empty did not tell that a read-only link stayed");
        }
        catch (ItemFailedException) { }
        Check.Require(Directory.Exists(link) && File.Exists(pc.At("target/kept")),"Empty deleted a read-only link or what it points to");
        File.SetAttributes(link,File.GetAttributes(link) & ~FileAttributes.ReadOnly);
    }

    private static async Task EmptyListed(Db db, ILocalFiles files, string root, string hash, IReadOnlyList<string> readOnly)
    {
        var listed = await files.EmptyBin!([],null,null,default);
        var removed = await files.EmptyBin([],null,listed,default);
        await db.PruneRecoveryAsync(entry => !removed.Contains(entry),default);
        Check.Require(listed.Count != 0 && removed.SetEquals(listed.Select(path => Path.GetFileName(path))) && await files.BinSizeAsync([],root,default)==0,"Empty retained a listed entry or a file");
        Check.Require(readOnly.All(entry => !Directory.Exists(entry)),"Empty retained a read-only entry");
        // A restore leaves its entry folder empty; that folder and its hint stay until the startup trim.
        for (var hint = await db.Observed.RecoveryAsync("old/a",hash,"",default); hint is {} copy; hint = await db.Observed.RecoveryAsync("old/a",hash,copy.Entry,default))
            Check.Require(!listed.Select(path => Path.GetFileName(path)).Contains(copy.Entry),"Empty retained the hint of a removed entry");
    }

    // One read-only file, one empty read-only folder, and one read-only folder holding a read-only file and an ordinary one, each recycled into the bin.
    private static async Task<IReadOnlyList<string>> ReadOnlyEntries(ILocalFiles files, PairDef pair, string root, Func<string,string> at)
    {
        Directory.CreateDirectory(at("read-only empty"));
        Directory.CreateDirectory(at("read-only folder"));
        File.WriteAllBytes(at("read-only folder/read-only"),[1]);
        File.WriteAllBytes(at("read-only folder/ordinary"),[2]);
        File.WriteAllBytes(at("read-only file"),[3]);
        File.SetAttributes(at("read-only empty"),FileAttributes.ReadOnly);
        File.SetAttributes(at("read-only folder/read-only"),FileAttributes.ReadOnly);
        File.SetAttributes(at("read-only folder"),FileAttributes.ReadOnly);
        File.SetAttributes(at("read-only file"),FileAttributes.ReadOnly);
        var entries = new List<string>();
        foreach (var name in new[] { "read-only file", "read-only empty", "read-only folder" })
            entries.Add(Path.Combine(root,(await files.Recycle(pair,name,files.Read(pair,name)!,default))!.Value.Entry));
        return entries;
    }

    // Clears the read-only attribute below these entries, so the fixture removes them after a failure too.
    private static void ClearReadOnly(IEnumerable<string> entries)
    {
        foreach (var entry in entries.Where(Directory.Exists))
            foreach (var item in Directory.EnumerateFileSystemEntries(entry,"*",SearchOption.AllDirectories).Prepend(entry))
                File.SetAttributes(item,File.GetAttributes(item) & ~FileAttributes.ReadOnly);
    }
}
