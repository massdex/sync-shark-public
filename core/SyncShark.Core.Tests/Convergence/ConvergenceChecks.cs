using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

internal static class ConvergenceChecks
{
    public static async Task Run(CheckArguments options) {
        int seed=options.Seed??0;
        foreach (var cap in new[] {2, 3, 4}) foreach (var row in Cases.FolderOperations())
            await new World(row.World, seed).RunAsync(row with {TurnSize = cap}, CancellationToken.None);
        var first=await Replay(seed); var second=await Replay(seed);
        Check.Require(first.SequenceEqual(second),$"smoke seed {seed}: replay differs");
        Console.WriteLine($"smoke seed {seed}: {first.Count} replay records matched");
        var rename=RenameWithOccupiedTarget();
        await new World(rename.World,seed).RunAsync(rename,CancellationToken.None);
        foreach(var row in Cases.Rows.Concat(CasesB.Rows)) await new World(row.World,seed).RunAsync(row,CancellationToken.None);
    }
    private static async Task<List<string>> Replay(int seed) {
        var random=new Random(seed); var version=0;
        byte[] Bytes()=>[..BitConverter.GetBytes(++version),..BitConverter.GetBytes(random.Next())];
        const string pair="A", root="Parent", remote="/Parent";
        var clock=new FakeTimeProvider(); using var pc=new PcUser(clock); Directory.CreateDirectory(pc.At(root));
        var account=new FakeDropbox(clock); account.User.CreateFolder(remote);
        var fault=new Fault(nameof(FakeDropbox.ReadOneAsync),0,1,FaultKind.RateLimited);
        CaseStep[] steps=[new Stimulus(pair,Side.Local,StimulusKind.CreateFile,"a",Bytes:Bytes()),
            new Stimulus(pair,Side.Remote,StimulusKind.CreateFile,"b",Bytes:Bytes()),new InjectFault(pair,fault),
            new Stimulus(pair,Side.Local,StimulusKind.Edit,"a",Bytes:Bytes()),new Stimulus(pair,Side.Remote,StimulusKind.Edit,"b",Bytes:Bytes(),Settle:true)];
        List<string> trace=[];
        foreach(var step in steps) {
            if(step is InjectFault f) {
                account.Faults.Add(f.Fault); var read=account.ReadOneAsync(remote+"/b",CancellationToken.None);
                Check.Require(!read.IsCompleted && TreeCompare.Remote(account,remote).Tree.Count==1,"Snapshot blocked or changed the account");
                Check.Require(clock.AdvanceToNextTimer(),"F-a did not wait for the retry boundary");
                Check.Require((await read).Facts!=null && !clock.AdvanceToNextTimer(),"F-a did not heal");
                trace.Add($"{f.Fault}:{clock.GetTimestamp()}"); continue;
            }
            var s=(Stimulus)step;
            if(s.Side==Side.Local) pc.Apply(root,s); else World.ChangeRemote(account.User,remote,s);
            if(s.Side==Side.Local) Check.Require(File.GetLastWriteTimeUtc(pc.At(PathNames.Child(root,s.Path)))==clock.GetUtcNow().UtcDateTime,"PC stamp differs from fixture time");
            trace.Add($"{s.Side}:{s.Operation}:{s.Path}:{VersionLedger.Id(s.Bytes!)}");
            if(s.Settle) {
                var local=TreeCompare.Local(pc.At(root)).Single(); var snapshot=TreeCompare.Remote(account,remote);
                var cloud=snapshot.Tree.Single();
                TreeCompare.Equal([new("a",((Stimulus)steps[^2]).Bytes)],[local],"PC checkpoint");
                TreeCompare.Equal([new("b",s.Bytes)],[cloud],"Dropbox checkpoint");
                trace.Add($"{snapshot.Cursor}:{local.Path}:{VersionLedger.Id(local.Bytes!)}:{cloud.Path}:{VersionLedger.Id(cloud.Bytes!)}");
            }
        }
        var online = Cases.Rows.Single(row => row.Random?.Family == RandomFamily.OnlineOnly);
        foreach (var action in Generate(online, RandomFamily.OnlineOnly, seed).Steps.Cast<Stimulus>())
            trace.Add($"{action.Side}:{action.Operation}:{action.Path}:{(action.Bytes == null ? "-" : VersionLedger.Id(action.Bytes))}");

        trace.Add(await ReplayOpenAndLoss(pc, root, Bytes(), Bytes(), Bytes()));
        return trace;
    }
    private static async Task<string> ReplayOpenAndLoss(PcUser pc, string root, byte[] identity, byte[] content, byte[] siblingIdentity) {
        pc.Register(root);
        var opened = PathNames.Child(root, "opened"); var unopened = PathNames.Child(root, "unopened");
        pc.PlacePointer(opened, identity); pc.PlacePointer(unopened, siblingIdentity);
        pc.Pin(opened, LocalFacts.Unpinned);
        pc.Pin(opened, LocalFacts.Pinned);
        var marked = pc.CloudInfo(opened);
        Check.Require(marked.Bits.HasFlag(LocalFacts.Pinned) && !marked.Bits.HasFlag(LocalFacts.Unpinned) &&
            LocalFacts.IsOnlineOnlyAttributes(marked.Bits), "Marking Keep alone must not supply bytes");
        pc.Fetch = (path, blob, _) => {
            Check.Require(path == opened && blob.AsSpan().SequenceEqual(identity), "Wrong fetch identity");
            pc.Transfer(path, content);
            return Task.CompletedTask;
        };
        var readBack = await pc.OpenFile(opened, CancellationToken.None);
        pc.Unregister(root);
        Check.Require(pc.RegisteredRoot == null && !File.Exists(pc.At(unopened)) && readBack.AsSpan().SequenceEqual(content) &&
            File.ReadAllBytes(pc.At(opened)).AsSpan().SequenceEqual(content), "Wrong files after unregister");
        return $"{marked.Bits}:{VersionLedger.Id(marked.Identity)}:{VersionLedger.Id(readBack)}";
    }
    internal static CaseRow Generate(CaseRow row,RandomFamily family,int seed) {
        var random=new Random(seed);
        int version=0;
        byte[] Bytes()=>[..BitConverter.GetBytes(++version),..BitConverter.GetBytes(random.Next())];
        var pair=row.Setup.Pairs[random.Next(row.Setup.Pairs.Count)].Pair;
        var side=random.Next(2)==0 ? Side.Local : Side.Remote;
        var other=side==Side.Local ? Side.Remote : Side.Local;
        var file="file-"+random.Next().ToString("x");
        var path=family==RandomFamily.OverlappingPairs && pair==row.Setup.Pairs[0].Pair ? "Child/"+file : file;
        Stimulus Write(Side s,StimulusKind op,bool settle=true)=>new(pair,s,op,path,Bytes:Bytes(),Settle:settle);
        // Generated rows use the same independent tree oracle as named rows, projected into each nested root.
        ExpectedPair[] End(string itemPath, byte[]? bytes, string owner) {
            var outer=row.Setup.Pairs[0].Pair;
            var full=owner==outer ? itemPath : "Child/"+itemPath;
            return row.Expected.Select(e=>{
                List<TreeEntry> tree=e.Pair==outer ? [new("Child",null)] : [];
                if(bytes!=null && (e.Pair==outer || full.StartsWith("Child/", StringComparison.Ordinal)))
                    tree.Add(new(e.Pair==outer ? full : full["Child/".Length..],bytes));
                return e with {PcTree=tree,RemoteTree=tree};
            }).ToArray();
        }
        List<CaseStep> steps=[];
        if (family == RandomFamily.OnlineOnly) {
            var otherFile = path + "-other";
            var first = Bytes(); var next = Bytes(); var sibling = Bytes();
            void Local(StimulusKind op, string name, byte[]? bytes = null) =>
                steps.Add(new Stimulus(pair, Side.Local, op, name, Bytes: bytes, Settle: true));
            steps.Add(new Stimulus(pair, Side.Remote, StimulusKind.CreateFile, path, Bytes: first, Settle: true));
            Local(StimulusKind.OpenFile, path, first);
            Local(StimulusKind.Edit, path, next);
            Local(StimulusKind.FreeSpace, path);
            Local(StimulusKind.KeepOnPc, path);
            steps.Add(new Stimulus(pair, Side.Remote, StimulusKind.CreateFile, otherFile, Bytes: sibling, Settle: true));
            Local(StimulusKind.RegistrationLoss, otherFile);
            Local(StimulusKind.OpenFile, otherFile, sibling);
            var resetFile = side == Side.Local ? path : otherFile;
            Local(StimulusKind.FreeSpace, resetFile);
            Local(StimulusKind.Reset, resetFile);
            TreeEntry[] end = [new(path, next), new(otherFile, sibling)];
            return row with { Steps = steps, Expected = [row.Expected.Single() with { PcTree = end, RemoteTree = end }] };
        }
        if(family==RandomFamily.FirstSync) {
            var inner=row.Setup.Pairs[^1];
            var stamp=DateTimeOffset.UnixEpoch.AddDays(1);
            var local=new TreeEntry("Child/"+file,Bytes(),stamp);
            var remote=new TreeEntry(file,[..Bytes(),0],stamp);
            var first=inner with { FirstSyncDone=false,RemoteTree=[..inner.RemoteTree,remote] };
            return row with {Expected=End(file,local.Bytes,inner.Pair),Setup=new([..row.Setup.PcTree,local],row.Setup.Pairs.Select(p=>p.Pair==inner.Pair?first:p).ToArray()),Steps=[new Stimulus(inner.Pair,Side.Local,StimulusKind.Repair,"",Settle:true)]};
        }
        if(family==RandomFamily.Exclusions) steps.Add(new Stimulus(pair,side,StimulusKind.AddExclusion,path,Settle:true));
        if(family==RandomFamily.FaultsAndRestarts) steps.Add(new InjectFault(pair,new(nameof(IRemoteWriter.UploadAsync),0,1,FaultKind.RateLimited)));
        if(family==RandomFamily.FolderDeletes) {
            steps.Add(new Stimulus(pair,side,StimulusKind.CreateFolder,path));
            steps.Add(new Stimulus(pair,side,StimulusKind.CreateFile,path+"/item",Bytes:Bytes(),Settle:true));
            steps.Add(new Stimulus(pair,other,StimulusKind.Delete,path,Settle:true));
        } else {
            steps.Add(Write(family==RandomFamily.FaultsAndRestarts ? Side.Local : side,StimulusKind.CreateFile));
            switch(family) {
                case RandomFamily.Conflicts:
                    var stamp=DateTimeOffset.UnixEpoch.AddDays(1);
                    steps.Add(Write(side,StimulusKind.Edit,false) with {Modified=stamp});
                    steps.Add(Write(other,StimulusKind.Edit) with {Modified=stamp}); break;
                case RandomFamily.Moves: steps.Add(new Stimulus(pair,other,StimulusKind.Move,path,path+"-moved",Settle:true)); break;
                case RandomFamily.Exclusions: steps.Add(new Stimulus(pair,side,StimulusKind.RemoveExclusion,path,Settle:true)); break;
                case RandomFamily.FaultsAndRestarts: steps.Add(new Restart(pair,RestartKind.Clean,Settle:true)); break;
                case RandomFamily.Churn: steps.Add(Write(Side.Local,StimulusKind.SafeSave,false)); steps.Add(Write(Side.Local,StimulusKind.SafeSave)); break;
                case RandomFamily.OverlappingPairs: steps.Add(Write(other,StimulusKind.Edit)); break;
                default: throw new ArgumentOutOfRangeException(nameof(family));
            }
        }
        var writes=steps.OfType<Stimulus>().Where(s=>s.Bytes!=null);
        var winner=family==RandomFamily.Conflicts ? writes.Last(s=>s.Side==Side.Local) : writes.Last();
        return row with {Steps=steps, Expected=End(family==RandomFamily.Moves ? path+"-moved" : path,
            family==RandomFamily.FolderDeletes ? null : winner.Bytes,pair)};
    }
    private static CaseRow RenameWithOccupiedTarget() {
        const string a="A",old="Before",dest="After",leaf="private.txt";
        TreeEntry folder=new(old,null), target=new(dest,null), child=new(old+"/"+leaf,[1]);
        TreeEntry moved=child with {Path=dest+"/"+leaf}, other=moved with {Bytes=[2]};
        PairRules rules=new([new(Side.Local,child.Path)],[]);
        return new("occupied-folder-rename",WorldKind.Single,new([folder,child],[new(a,[folder],null,new Dictionary<string,DeletionRecord>(),Rules:rules)]),
            [new Stimulus(a,Side.Remote,StimulusKind.CreateFolder,dest),
             new Stimulus(a,Side.Remote,StimulusKind.CreateFile,other.Path,Bytes:other.Bytes), new Stimulus(a,Side.Local,StimulusKind.Move,old,dest)],
            [new(a,EndState.Converged,[target,moved],[target,other],[new(Side.Remote,Op.DeleteRemote,old)],[],[])]);
    }
}
