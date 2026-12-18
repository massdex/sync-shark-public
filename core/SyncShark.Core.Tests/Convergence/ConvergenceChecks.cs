using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

internal static class ConvergenceChecks
{
    private static IDeviceFixture Pc(FakeTimeProvider clock) => new PcUser(clock);
    public static async Task Run(CheckArguments options) {
        int seed=options.Seed??0;
        int ran=0, skipped=0, dropped=0;
        async Task RunRow(CaseRow row) {
            if (await new World(row.World,seed,Pc).RunAsync(row,CancellationToken.None)) ran++;
            else if (row.DroppedReason != null) dropped++; else skipped++;
        }
        foreach (var cap in new[] {2, 3, 4}) foreach (var row in Cases.FolderOperations())
            await RunRow(row with {TurnSize = cap});
        var first=await Replay(seed); var second=await Replay(seed);
        Check.Require(first.SequenceEqual(second),$"smoke seed {seed}: replay differs");
        Console.WriteLine($"smoke seed {seed}: {first.Count} replay records matched");
        var rename=RenameWithOccupiedTarget();
        await RunRow(rename);
        foreach(var row in Cases.Rows.Concat(CasesB.Rows)) await RunRow(row);
        var totals=$"run={ran}, capability-skipped={skipped}, decision-dropped={dropped}";
        Check.Require(ran != 0, totals);
        Console.WriteLine(totals);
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
                var local=PcUser.Local(pc.At(root)).Single(); var snapshot=TreeCompare.Remote(account,remote);
                var cloud=snapshot.Tree.Single();
                TreeCompare.Equal([new("a",((Stimulus)steps[^2]).Bytes)],[local],"PC checkpoint");
                TreeCompare.Equal([new("b",s.Bytes)],[cloud],"Dropbox checkpoint");
                trace.Add($"{snapshot.Cursor}:{local.Path}:{VersionLedger.Id(local.Bytes!)}:{cloud.Path}:{VersionLedger.Id(cloud.Bytes!)}");
            }
        }
        var online = Cases.Rows.Single(row => row.Random?.Family == RandomFamily.OnlineOnly);
        foreach (var action in CaseGenerator.Generate(online, RandomFamily.OnlineOnly, seed).Steps.Cast<Stimulus>())
            trace.Add($"{action.Side}:{action.Operation}:{action.Path}:{(action.Bytes == null ? "-" : VersionLedger.Id(action.Bytes))}");

        return trace;
    }
    private static CaseRow RenameWithOccupiedTarget() {
        const string a="A",old="Before",dest="After",leaf="private.txt";
        TreeEntry folder=new(old,null), target=new(dest,null), child=new(old+"/"+leaf,[1]);
        TreeEntry moved=child with {Path=dest+"/"+leaf}, other=moved with {Bytes=[2]};
        PairRules rules=new([new(child.Path)],[]);
        return new("occupied-folder-rename",WorldKind.Single,new([folder,child],[new(a,[folder],null,new Dictionary<string,DeletionRecord>(),Rules:rules)]),
            [new Stimulus(a,Side.Remote,StimulusKind.CreateFolder,dest),
             new Stimulus(a,Side.Remote,StimulusKind.CreateFile,other.Path,Bytes:other.Bytes), new Stimulus(a,Side.Local,StimulusKind.Move,old,dest)],
            [new(a,EndState.Converged,[target,moved],[target,other],[new(Side.Remote,Op.DeleteRemote,old)],[],[])]);
    }
}
