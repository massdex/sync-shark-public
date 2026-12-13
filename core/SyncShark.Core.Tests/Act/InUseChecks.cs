using System.IO.MemoryMappedFiles;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.LocalFeed;
namespace SyncShark.Core.Tests.Act;
internal static class InUseChecks
{
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var path=Path.Combine(dir.FullName,"file"); File.WriteAllText(path,"locked");
            var expected=LocalStat.Read(path); using(var held=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                try {using var read=new LocalWrites().Source(pair,"file",expected); throw new InvalidDataException("Read a locked source");}
                catch(IOException e) when(LocalErrors.Cause(e,TextKey.ReadLocalFailed)==TextKey.FailLocalInUse) { }
            }
            using (var available=new LocalWrites().Source(pair,"file",expected)) Check.Require(available.Length==expected!.Size,"Source did not recover after release");
            await OpenFileUpload(pair,path);
            await SameSizeOpenSave(pair,path);
            await ChangedAtEnd(pair);
        }
        finally {dir.Delete(true);}
    }

    // A device whose end check reports the change itself, rather than as a failed read.
    private sealed class ReportsChange(ILocalFiles files, string changed) : ILocalFiles
    {
        public void CheckName(string path) => files.CheckName(path);
        public string LocalPath(string path) => files.LocalPath(path);
        public LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
        public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
        public bool RootExists(string path) => files.RootExists(path);
        public Task<string?> ReadDesktopFixNamesAsync(string file, CancellationToken ct) => files.ReadDesktopFixNamesAsync(file, ct);
        public void DeleteDesktopFixNames(string file) => files.DeleteDesktopFixNames(file);
        public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) =>
            new(files.Source(pair, path, expected), path == changed ? () => throw new ChangedUnderneathException(path) : null);
        public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
        public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
        public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Recycle(pair, path, expected, ct, newHash);
        public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) =>
            files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash);
        public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => files.RootIdentity(path);
        public Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => files.TrimBinAsync(pairRoots, clock, ct);
        public bool MayMoveStage(PairDef pair, string path) => files.MayMoveStage(pair, path);
    }

    private static async Task ChangedAtEnd(PairDef pair)
    {
        var clock = new TestDoubles.FakeTimeProvider();
        await using var db = await Db.OpenAsync(Path.Combine(pair.LocalRoot,"changed-at-end.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var remote = new FakeDropbox(clock);
        bool relist = false;
        var actor = new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new ReportsChange(new LocalWrites(),"edited"),remote,remote,SettingsParser.Load(),new Loop.RepairChecks.Log(_=>{}),clock,()=>relist=true);
        using var read = db.Connect();
        ItemRow Row(string name) => read.Find(pair.Id,PathNames.Key(name))!;
        foreach (var name in new[]{"kept","edited"}) File.WriteAllText(Path.Combine(pair.LocalRoot,name),name);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("kept",LocalStat.Read(Path.Combine(pair.LocalRoot,"kept"))),new("edited",LocalStat.Read(Path.Combine(pair.LocalRoot,"edited")))],null,default);
        await actor.RunAsync([new(Op.Upload,Row("kept")),new(Op.Upload,Row("edited"))],true,default);
        Check.Require(Row("kept").Base != null && Row("edited") is { Base: null, Tries: 1 } && !relist && remote.History.Count == 1,
            "A source changed at its end was not refused alone, or requested a relist");
    }

    private static async Task SameSizeOpenSave(PairDef pair, string path)
    {
        var remote = new FakeDropbox(TimeProvider.System);
        var settings = SettingsParser.Load();
        await using var db = await Db.OpenAsync(Path.Combine(pair.LocalRoot,"same-size.db"),default);
        await db.Pairs.AddAsync(pair,default);
        string? uploadLine = null;
        var log = new Loop.RepairChecks.Log(line => { if (line.StartsWith("Effect	Upload	",StringComparison.Ordinal)) uploadLine = line; });
        var actor = new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),remote,remote,settings,log,TimeProvider.System,()=>{});
        using var read = db.Connect();
        ItemRow Row() => read.Find(pair.Id,PathNames.Key("file"))!;
        Task Observe() => db.Observed.ApplyLocalAsync(pair.Id,[new("file",LocalStat.Read(path))],null,default);

        File.WriteAllText(path,"before");
        await Observe();
        await actor.RunAsync([new(Op.Upload,Row())],true,default);
        Check.Require(uploadLine?.Split(LogLine.FieldSeparator) is [_,_,"file",_,"Remote","6"], "Upload did not log the six installed bytes");
        string replacement = path + ".save";
        using var held = File.Open(replacement,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.ReadWrite | FileShare.Delete);
        held.Write("edited"u8);
        held.Flush();
        File.Move(replacement,path,true);
        await Observe();
        var input = new DecideInput(Row(),null,DateTimeOffset.UtcNow,null,false,null,remote.Clock,settings.CaseRenameSuffix);
        var need = Decider.For(input);
        Check.Require(input.Row.Base != null && need.Op == Op.NeedHash,need.ToString());
        var ready = await actor.PrepareAsync([need],default);
        var upload = Decider.For(input with { LocalHash = ready.Single().LocalHash });
        Check.Require(upload.Op == Op.Upload,upload.ToString());
        await actor.RunAsync([upload],true,default);
        var rev = Row().Base!.RemoteRev!;
        using var content = remote.OpenRevision(rev);
        using var bytes = new MemoryStream();
        await content.CopyToAsync(bytes);
        Check.Require(bytes.ToArray().AsSpan().SequenceEqual("edited"u8), rev);
    }

    // Interpose the competing write after the last source byte, immediately before the real transport probes EOF.
    private sealed class AfterData(Stream source, Action write) : MemoryStream
    {
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = await source.ReadAsync(buffer, ct);
            if (n > 0 && source.Position == source.Length) write();
            return n;
        }
    }

    private static async Task OpenFileUpload(PairDef pair, string path)
    {
        var clock = new TestDoubles.FakeTimeProvider();
        await using var db = await Db.OpenAsync(Path.Combine(pair.LocalRoot,"fixture.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var remote = new FakeDropbox(clock);
        var writer = new ActorChecks.Provider();
        var actor = new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),remote,writer,SettingsParser.Load(),new Loop.RepairChecks.Log(_=>{}),clock,()=>{});
        using var read = db.Connect();
        ItemRow Row() => read.Find(pair.Id,PathNames.Key("file"))!;
        async Task Upload()
        {
            await db.Observed.ApplyLocalAsync(pair.Id,[new("file",LocalStat.Read(path))],null,default);
            await actor.RunAsync([new(Op.Upload,Row())],true,default);
        }
        async Task<bool> Due() => Row().Base == null && await db.Observed.NextDueAsync(pair.Id,default) > clock.GetUtcNow().ToUnixTimeMilliseconds();

        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        byte[] old = "AAAABBBB"u8.ToArray(), next = "CCCCDDDD"u8.ToArray();
        File.WriteAllBytes(path,old);
        using var held = File.Open(path,FileMode.Open,FileAccess.ReadWrite,share);
        int submissions = 0;
        writer.Upload = async item => { submissions++; return (await remote.UploadAsync([item],default)).Single(); };
        using (var mapping = MemoryMappedFile.CreateFromFile(held,null,0,MemoryMappedFileAccess.ReadWrite,HandleInheritability.None,true))
        using (var view = mapping.CreateViewAccessor())
        using (var raw = new FileStream(path,FileMode.Open,FileAccess.Read,share,1))
        {
            byte[] mixed = new byte[old.Length]; int half = mixed.Length / 2;
            raw.ReadExactly(mixed.AsSpan(0,half)); view.WriteArray(0,next,0,next.Length); view.Flush(); raw.ReadExactly(mixed.AsSpan(half));
            Check.Require(mixed.AsSpan().SequenceEqual("AAAADDDD"u8),"Unprotected read did not reproduce the mapped-writer mixture");
            await Upload();
            Check.Require(submissions == 0 && remote.History.Count == 0 && await Due(),"Mapped source reached the provider or stopped retrying");
        }

        bool wrote = false, published = false;
        using var wire = new MemoryStream();
        using var http = new HttpClient(new ReplyWire(async (request,ct) => {
            await request.Content!.CopyToAsync(wire,ct); published = true; return await Json("{}"); }));
        var transport = Provider(http);
        var upload = writer.Upload;
        foreach (bool append in new[]{false,true})
        {
            wrote=false;
            writer.Upload = async item => {
                using var tapped = new AfterData(item.Content,()=>{ held.Position=append ? held.Length : 0; held.Write(old); held.Flush(); wrote=true; });
                return (await transport.UploadAsync([item with { Content=tapped }],default)).Single(); };
            int triesBeforeBreak = Row().Tries;
            await Upload();
            Check.Require(Row().Tries == triesBeforeBreak + 1 && Row().LastError == nameof(TextKey.FailLocalInUse) && wrote && !published && wire.Length == 0 && await Due(),"Concurrent write sent bytes, lost the in-use reason, or stopped retrying");
        }

        string replacement = path + ".tmp";
        File.WriteAllBytes(replacement,next); File.Move(path,path + ".previous"); File.Move(replacement,path);
        using var saved = File.Open(path,FileMode.Open,FileAccess.ReadWrite,share);
        writer.Upload = upload;
        await Upload();
        var rev = remote.History.Single().Rev!;
        using var revision = remote.OpenRevision(rev); using var bytes = new MemoryStream(); await revision.CopyToAsync(bytes);
        Check.Require(submissions == 1 && bytes.ToArray().SequenceEqual(next) && Row().Base?.RemoteRev == rev,"Open replacement did not sync its exact saved revision");
    }
}
