using Android.App;
using Android.OS;
using Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using System.Security.Cryptography;
using static SyncShark.Core.Tests.Convergence.StimulusKind;

[assembly: UsesPermission(global::Android.Manifest.Permission.ManageExternalStorage)]
namespace SyncShark.Android.Tests;

/// <summary>Emulator instrumentation entry point; reports all independent failures and each excluded case.</summary>
[Instrumentation(Name = "runner.AndroidChecks", TargetPackage = "io.massdex.syncshark.tests")]
public sealed class ConvergenceTests : Instrumentation
{
    public ConvergenceTests() { }
    public ConvergenceTests(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate(Bundle? arguments) { base.OnCreate(arguments); Start(); }
    public override async void OnStart()
    {
        try { await Task.Run(RunSuite); }
        catch (Exception e) { var error = new Bundle(); error.PutString("stream", e.ToString()); Finish(Result.Canceled, error); }
    }

    private async Task RunSuite()
    {
        var result = new Bundle();
        var failures = new List<string>();
        var skipped = new List<string>();
        async Task Run(string id, Func<Task> test)
        {
            try { await test().ConfigureAwait(false); }
            catch (Exception e) { failures.Add(id + ": " + e); }
        }
        var rows = Cases.Rows.Concat(CasesB.Rows).Concat(new[] { 2, 3, 4 }.SelectMany(cap => Cases.FolderOperations().Select(row => row with { TurnSize = cap }))).ToArray();
        Check.Require(rows.Length != 0, "No shared cases available");
        foreach (var row in rows.SelectMany<CaseRow, CaseRow>(source => source.Random is {} family
            ? family.Seeds.DefaultIfEmpty(0).Select(seed => CaseGenerator.Generate(source, family.Family, seed)) : [source]))
        {
            var reason = Skip(row);
            if (reason != null) { skipped.Add(row.Id + ": " + reason); continue; }
            await Run(row.Id, async () => {
                await using var world = new TestHost(TargetContext!);
                await Execute(world, row);
            });
        }
        foreach (var scenario in new[] { "occupied target", "failed bin copy", "full bin", "changed upload" })
            await Run(scenario, async () => { using var disk = new TestStorage(TargetContext!); await LocalSafetyTests.Run(disk, TargetContext!, scenario); });
        await Run("interrupted Save and Sync again", async () => { await using var world = new TestHost(TargetContext!); await FolderSettingsTests.InterruptedSave(world); });
        foreach (var interruption in new[] { "cursor", "root", "permission", "volume" })
            await Run("walk interrupted: " + interruption, async () => { await using var world = new TestHost(TargetContext!); await StartupCursorTests.Run(world, interruption); });
        foreach (var boundary in new[] { "walk", "download", "recycle", "record" })
            await Run("kill " + boundary, () => CrashProbe.Restart(TargetContext!, boundary));
        foreach (var entry in skipped) global::Android.Util.Log.Info("SyncTests", "SKIP " + entry);
        foreach (var entry in failures) global::Android.Util.Log.Error("SyncTests", entry);
        result.PutString("stream", string.Join("\n", skipped.Select(s => "SKIP " + s).Concat(failures.Select(s => "FAIL " + s))));
        Finish(failures.Count == 0 ? Result.Ok : Result.Canceled, result);
    }
    private static string? Skip(CaseRow row)
    {
        if (row.DroppedReason != null) return "retired by shared suite: " + row.DroppedReason;
        if (row.RemovableVolumeOnly) return "removable volume";
        if (row.Random?.Family == RandomFamily.OnlineOnly) return "Windows placeholder residency";
        if (row.Expected.SelectMany(e => e.Notices).Any(n => n.Cause == TextKey.FailNameForbidden && n.Path != null && !PathNames.IsWindowsTransferPath(n.Path)))
            return "Windows-only filename restriction";
        var reasons = row.Steps.Select(s => s switch {
            CreateJunction => "junction", TrimBin => "Windows bin trim",
            Stimulus { Operation: HardLink or OpenInUse or CloseInUse or CreateReparseLink or CreatePlaceholder or FreeSpace or KeepOnPc or OpenFile or RegistrationLoss } x => x.Operation.ToString(),
            InjectFault { Fault.Kind: FaultKind.FileInUse } => "Windows open file sharing",
            InjectFault { Fault.Kind: FaultKind.AccessDenied } => "Windows ACL denial",
            _ => null }).Where(s => s != null).ToList();
        foreach (var e in row.Setup.PcTree.Where(e => e.Access != EntryAccess.Normal)) reasons.Add(e.Access == EntryAccess.Unreadable ? "Windows metadata ACL" : e.Access.ToString());
        return reasons.Count == 0 ? null : string.Join(", ", reasons.Distinct());
    }
    private static async Task Execute(TestHost world, CaseRow row)
    {
        Directory.CreateDirectory(world.Parent);
        foreach (var e in row.Setup.PcTree) Local(world.Parent, new("", Side.Local, e.Bytes == null ? CreateFolder : CreateFile, e.Path, Bytes: e.Bytes, Modified: e.Modified));
        await world.Open();
        foreach (var config in row.Setup.Pairs) await world.Add(config, row);
        var ledger = new VersionLedger();
        IEnumerable<TreeEntry> Present() => world.Accounts.SelectMany(p => Trees(world.Definition(p.Key), p.Value).SelectMany(tree => tree));
        ledger.Observe(Present());
        await world.Start();
        if (row.Setup.Pairs.Any(p => p.BaseRows == null)) await world.Settle();
        var offsets = Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern).ToDictionary(f => f, f => new FileInfo(f).Length);
        await ApplySteps(world, row, ledger, Present);
        await world.Settle();
        await Verify(world, row, ledger, Present, offsets);
    }
    private static async Task ApplySteps(TestHost world, CaseRow row, VersionLedger ledger, Func<IEnumerable<TreeEntry>> Present)
    {
        var crashes = new Dictionary<(string, Fault), TaskCompletionSource<Task>>();
        foreach (var step in row.Steps)
        {
            if (step is global::SyncShark.Core.Tests.Convergence.AddPair add) { await world.Stop(); await world.Open(); await world.Add(add.Configuration, row); await world.Start(); }
            else
            {
                var pair = world.Definition(step.Pair);
                var cloud = world.Accounts[step.Pair];
                void Apply(Stimulus x)
                {
                    var sides = Trees(pair, cloud);
                    var before = sides[x.Side == Side.Local ? 0 : 1].Where(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(x.Path))).ToArray();
                    if (x.Side == Side.Local) Local(pair.LocalRoot, x); else Remote(pair.RemoteRoot, cloud, x);
                    if (x.Operation is Edit or EditKeepingSizeAndTime or SafeSave or Delete or ReplaceFileWithFolder or ReplaceFolderWithFile) ledger.UserRemoved(before, Present());
                    if (x.Bytes != null) ledger.Observe([new(x.Path, x.Bytes)]);
                }
                switch (step)
                {
                    case InjectFault f:
                        if (f.Fault.Kind == FaultKind.Changed && f.OnFire != null) cloud.RacingEdit = _ => { cloud.RacingEdit = null; Apply(f.OnFire ?? throw new InvalidDataException(f.Fault.ToString())); };
                        if (f.Fault.Kind == FaultKind.LostAfterWrite)
                        {
                            var fired = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
                            crashes[(pair.Id, f.Fault)] = fired;
                            cloud.AfterLostWrite = actual => { if (actual == f.Fault) { cloud.AfterLostWrite = null; if (f.OnFire != null) Apply(f.OnFire); if (row.Steps.OfType<Restart>().Any(r => r.Kind == RestartKind.CrashAfterMember && r.Pair == pair.Id && r.AtMember == actual)) fired.TrySetResult(world.Stop()); } };
                        }
                        cloud.Faults.Add(f.Fault); break;
                    case DuringDownload race: cloud.DuringDownload = () => { cloud.DuringDownload = null; Apply(race.Edit); }; break;
                    case BeforeRemoteMove move: cloud.BeforeMove = _ => { cloud.BeforeMove = null; cloud.User.Delete(PathNames.RootedDropboxPath(pair.RemoteRoot, move.Child)); }; break;
                    case Restart restart:
                        if (restart.Kind == RestartKind.CrashAfterMember) await crashes[(pair.Id, restart.AtMember!)].Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds)); else await world.Stop();
                        if (restart.Kind == RestartKind.LoseCursor) await world.DeleteCursor(pair.Id);
                        await world.Open();
                        await world.Start(); break;
                    case SyncShark.Core.Tests.Convergence.RemovePair:
                        await world.Call("pair.remove", new SyncShark.Cli.Shared.Api.RemovePair(pair.Id)); world.Accounts.Remove(pair.Id); break;
                    case Stimulus { Operation: Repair }: await world.Call("pair.repair", new RepairPair(pair.Id)); break;
                    case Stimulus { Operation: Retry } retry: await world.Call("item.retry", new ItemPath(pair.Id, retry.Path)); break;
                    case Stimulus { Operation: AddExclusion or RemoveExclusion } x: await world.Save(pair.Id, x.Path, x.Operation == AddExclusion ? FolderStateChange.NotSynced : FolderStateChange.Synced); break;
                    case Stimulus { Operation: SetIgnores } x: await world.Call("pair.update", new PairUpdate(pair.Id, Ignores: IgnoreRule.ParseForEdit(x.Target ?? x.Path).ToArray())); break;
                    case Stimulus { Operation: AcceptRootsKeep or AcceptRootsFirstSync } x: await world.Call("pair.acceptRoots", new AcceptRoots(pair.Id, x.Operation == AcceptRootsKeep ? OptionKeys.KeepValue : OptionKeys.FirstSyncValue)); break;
                    case Stimulus x: Apply(x); break;
                    default: throw new InvalidDataException(step.ToString());
                }
            }
            if (step.Settle) await world.Settle();
        }
    }
    private static async Task Verify(TestHost world, CaseRow row, VersionLedger ledger, Func<IEnumerable<TreeEntry>> Present, Dictionary<string,long> offsets)
    {
        foreach (var expected in row.Expected)
        {
            var pair = world.Definition(expected.Pair);
            var cloud = world.Accounts[pair.Id];
            Check.Require(cloud.Faults.PendingCount == 0 && cloud.DuringDownload == null && cloud.BeforeMove == null, row.Id + ": untriggered fault");
            var sides = Trees(pair, cloud);
            Equal(expected.PcTree, sides[0]); Equal(expected.RemoteTree, sides[1]);
            if (row.TurnSize != null && row.CheckNotices)
            {
                var notices = new HashSet<ExpectedNotice>();
                await foreach (var n in world.Store.Pairs.NoticesAsync(pair.Id, default)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                Check.Require(notices.All(n => expected.Notices.Any(e => e.Cause == n.Cause)), "Unexpected notice: " + row.Id);
                foreach (var file in Directory.EnumerateFiles(world.Disk.State, pair.Id + ResourceNames.LogNameSeparator + ResourceNames.LogPattern))
                    await foreach (var (line, valid) in new LogFiles().ReadAsync(file, offsets.GetValueOrDefault(file), new FileInfo(file).Length, SettingsParser.Load().LogReadBufferBytes, default))
                        if (valid && line != null && RunEvent.Parse(line[(line.IndexOf(LogLine.FieldSeparator) + 1)..]) is { Kind: RunEventKind.Effect } effect && Enum.TryParse<TextKey>(effect.Detail, out var cause)) notices.Add(new(effect.Path, cause));
                Check.Require(expected.Notices.All(notices.Contains), "Missing expected notice: " + row.Id);
            }
        }
        var bin = Path.Combine(world.Disk.State, ResourceNames.RootBinFolder);
        var saved = Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories).Select(f => VersionLedger.Id(File.ReadAllBytes(f))) : [];
        ledger.AssertRecoverable(saved.Concat(Present().Where(e => e.Bytes != null).Select(e => VersionLedger.Id(e.Bytes!)))
            .Concat(world.Accounts.Values.SelectMany(c => c.History.Select(h => { using var rev = c.OpenRevision(h.Rev!); return Convert.ToHexString(SHA256.HashData(rev)); }))));
    }
    private static void Local(string root, Stimulus s)
    {
        string file = Path.Combine(root, s.Path), destination = Path.Combine(root, s.Target ?? "");
        bool dir = Directory.Exists(file);
        switch (s.Operation)
        {
            case ReplaceRoot: Directory.Move(root, root + ".original"); Directory.CreateDirectory(root); return;
            case RestoreRoot: Directory.Move(root, root + ".replacement"); Directory.Move(root + ".original", root); return;
            case ReplaceFileWithFolder: File.Delete(file); goto case CreateFolder;
            case CreateFolder: Directory.CreateDirectory(file); break;
            case ReplaceFolderWithFile: Directory.Delete(file, true); goto case CreateFile;
            case CreateFile: Directory.CreateDirectory(Path.GetDirectoryName(file)!); using (var stream = new FileStream(file, FileMode.CreateNew)) stream.Write(s.Bytes!); break;
            case Edit: File.WriteAllBytes(file, s.Bytes!); break;
            case EditKeepingSizeAndTime: var time = File.GetLastWriteTimeUtc(file); Check.Require(new FileInfo(file).Length == s.Bytes!.Length, file); File.WriteAllBytes(file, s.Bytes); File.SetLastWriteTimeUtc(file, time); return;
            case SafeSave: var stage = file + Guid.NewGuid().ToString("N"); File.WriteAllBytes(stage, s.Bytes!); File.Move(stage, file, true); break;
            case Move: case RenameCase: if (dir) Directory.Move(file, destination); else File.Move(file, destination); return;
            case Delete: if (dir) Directory.Delete(file, true); else File.Delete(file); return;
            default: throw new NotSupportedException(s.Operation.ToString());
        }
        if (s.Modified is {} stamp) File.SetLastWriteTimeUtc(file, stamp.UtcDateTime);
    }
    private static void Remote(string root, FakeDropbox cloud, Stimulus s)
    {
        var p = PathNames.RootedDropboxPath(root, s.Path); long? stamp = s.Modified?.ToUnixTimeSeconds();
        switch (s.Operation)
        {
            case ReplaceRoot: cloud.User.Move(root, root + ".original"); cloud.User.CreateFolder(root); break;
            case RestoreRoot: cloud.User.Delete(root); cloud.User.Move(root + ".original", root); break;
            case ReplaceFileWithFolder: cloud.User.Delete(p); goto case CreateFolder;
            case CreateFolder: cloud.User.CreateFolder(p); break;
            case CreateFile: cloud.User.Create(p, s.Bytes!, stamp); break;
            case Edit: cloud.User.Edit(p, s.Bytes!, stamp); break;
            case ReplaceFolderWithFile: cloud.ReplaceFolder(p, s.Bytes!, stamp); break;
            case Move: case RenameCase: cloud.User.Move(p, PathNames.RootedDropboxPath(root, PathNames.NormalizeRelative(s.Target!))); break;
            case Delete: cloud.User.Delete(p); break;
            default: throw new NotSupportedException(s.Operation.ToString());
        }
    }
    private static List<TreeEntry>[] Trees(PairDef pair, FakeDropbox cloud)
    {
        var local = Directory.EnumerateFileSystemEntries(pair.LocalRoot, "*", SearchOption.AllDirectories)
            .Where(p => !StageNames.IsStage(Path.GetFileName(p))).Select(p => new TreeEntry(Path.GetRelativePath(pair.LocalRoot, p), Directory.Exists(p) ? null : File.ReadAllBytes(p))).ToList();
        var remote = cloud.Snapshot(pair.RemoteRoot).Entries.Select(e => {
            var facts = e.Facts!;
            using var stream = facts.IsFolder ? null : cloud.OpenRevision(facts.Rev!);
            using var bytes = new MemoryStream(); stream?.CopyTo(bytes);
            return new TreeEntry(PathNames.RelativeUnderDropboxRoot(pair.RemoteRoot, e.Path)!, facts.IsFolder ? null : bytes.ToArray(), Access: facts.Size < 0 ? EntryAccess.Unreadable : EntryAccess.Normal);
        }).ToList();
        return [local, remote];
    }
    private static void Equal(IReadOnlyList<TreeEntry> expected, List<TreeEntry> actual)
    {
        var paths = actual.ToDictionary(e => e.Path, StringComparer.Ordinal);
        Check.Require(paths.Count == expected.Count, "Wrong tree: " + string.Join(", ", paths.Keys));
        foreach (var e in expected) Check.Require(paths.TryGetValue(e.Path, out var a) && a.Access == e.Access &&
            (e.Bytes == null ? a.Bytes == null : a.Bytes != null && (e.Access == EntryAccess.Unreadable || a.Bytes.SequenceEqual(e.Bytes))), "Wrong version: " + e.Path);
    }
}
