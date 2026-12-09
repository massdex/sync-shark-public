using Android.App;
using Android.OS;
using Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Decide;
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
        foreach (var source in rows)
        foreach (int? seed in source.Random is {} family ? family.Seeds.DefaultIfEmpty(0).Select(n => (int?)n) : new int?[] { null })
        {
            var row = seed is int n ? CaseGenerator.Generate(source, source.Random!.Family, n) : source;
            var reason = Skip(row);
            if (reason != null) { skipped.Add(row.Id + ": " + reason); continue; }
            await Run($"{row.Id} cap={row.TurnSize?.ToString() ?? "default"} seed={seed?.ToString() ?? "named"}", async () => {
                await using var world = new TestHost(TargetContext!);
                try { await Execute(world, row); }
                catch (Exception failure) { throw new InvalidDataException(await world.Describe(failure), failure); }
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
        foreach (var e in row.Setup.PcTree) Local(world, world.Parent, new("", Side.Local, e.Bytes == null ? CreateFolder : CreateFile, e.Path, Bytes: e.Bytes, Modified: e.Modified));
        await world.Open();
        foreach (var config in row.Setup.Pairs) await world.Add(config, row);
        var ledger = new VersionLedger();
        IEnumerable<TreeEntry> Present() => world.Accounts.SelectMany(p => Trees(world.Definition(p.Key), p.Value).SelectMany(tree => tree));
        ledger.Observe(Present());
        await world.Start();
        if (row.Setup.Pairs.Any(p => p.BaseRows == null)) await world.Settle(row);
        var offsets = Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern).ToDictionary(f => f, f => new FileInfo(f).Length);
        await ApplySteps(world, row, ledger);
        await world.Settle(row);
        await Verify(world, row, ledger, Present, offsets);
    }
    private static async Task ApplySteps(TestHost world, CaseRow row, VersionLedger ledger)
    {
        var crashes = new Dictionary<(string, Fault), TaskCompletionSource<Task>>();
        var interruptedListings = new HashSet<string>();
        static bool External(CaseStep step) => step is Stimulus { Operation: CreateFile or CreateFolder or Edit or EditKeepingSizeAndTime or Move or RenameCase or Delete or ReplaceFileWithFolder or ReplaceFolderWithFile or SafeSave };
        using var fence = world.Database();
        for (int i = 0; i < row.Steps.Count;)
        {
            int end = i + 1;
            if (External(row.Steps[i]))
                while (end < row.Steps.Count && !row.Steps[end-1].Settle && External(row.Steps[end])) end++;
            // Hold observation writes only while simulating concurrent user actions. Never hold this over a host call or settle.
            if (end - i > 1 && fence.State != System.Data.ConnectionState.Open) await fence.OpenAsync();
            using (end - i > 1 ? fence.BeginTransaction(deferred: false) : null)
                for (; i < end; i++) await Step(row.Steps[i]);
            if (row.Steps[end-1].Settle) await world.Settle(row);
        }
        async Task Step(CaseStep step)
        {
            if (step is global::SyncShark.Core.Tests.Convergence.AddPair add) { await world.Stop(); await world.Open(); await world.Add(add.Configuration, row); await world.Start(); }
            else
            {
                var pair = world.Definition(step.Pair);
                var cloud = world.Accounts[step.Pair];
                void Apply(Stimulus x)
                {
                    bool removes = x.Operation is Edit or EditKeepingSizeAndTime or SafeSave or Delete or ReplaceFileWithFolder or ReplaceFolderWithFile;
                    if (removes)
                    {
                        var sides = Trees(pair, cloud);
                        var changed = sides[(int)x.Side];
                        bool Affected(TreeEntry e) => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(x.Path));
                        ledger.UserRemoved(changed.Where(Affected), changed.Where(e => !Affected(e)).Concat(sides[(int)(x.Side == Side.Local ? Side.Remote : Side.Local)]));
                    }
                    if (row.Random != null && x is { Side: Side.Local, Operation: Edit, Modified: null })
                    {
                        var tick = Task.Delay(TimeSpan.FromSeconds(1), world.Clock, CancellationToken.None);
                        while (!tick.IsCompleted) world.Clock.AdvanceToNextTimer();
                    }
                    if (x.Side == Side.Local) Local(world, pair.LocalRoot, x); else Remote(pair.RemoteRoot, cloud, x, world.Clock);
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
                        if (f.Fault is { Call: nameof(IRemoteReader.ListAsync), Kind: FaultKind.ListingFailed }) interruptedListings.Add(pair.Id);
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
                    case Stimulus { Operation: Repair }:
                        if (!interruptedListings.Remove(pair.Id)) await world.Call("pair.repair", new RepairPair(pair.Id));
                        else
                        {
                            var attempt = await world.Call("pair.repair", new RepairPair(pair.Id), ApiResult.Failed);
                            Check.Require(attempt.ValueKind == System.Text.Json.JsonValueKind.Object && attempt.GetProperty("detail").GetString()!.Split("; ").Contains("remote=0") && cloud.Faults.PendingCount == 0,
                                "Repair failed without consuming the scripted interrupted listing: " + attempt);
                        }
                        break;
                    case Stimulus { Operation: Retry } retry: await world.Call("item.retry", new ItemPath(pair.Id, retry.Path)); break;
                    case Stimulus { Operation: AddExclusion or RemoveExclusion } x: await world.Save(pair.Id, x.Path, x.Operation == AddExclusion ? FolderStateChange.NotSynced : FolderStateChange.Synced); break;
                    case Stimulus { Operation: SetIgnores } x: await world.Call("pair.update", new PairUpdate(pair.Id, Ignores: IgnoreRule.ParseForEdit(x.Target ?? x.Path).ToArray())); break;
                    case Stimulus { Operation: AcceptRootsKeep or AcceptRootsFirstSync } x: await world.Call("pair.acceptRoots", new AcceptRoots(pair.Id, x.Operation == AcceptRootsKeep ? OptionKeys.KeepValue : OptionKeys.FirstSyncValue)); break;
                    case Stimulus x: Apply(x); break;
                    default: throw new InvalidDataException(step.ToString());
                }
            }
        }
    }
    private static async Task Verify(TestHost world, CaseRow row, VersionLedger ledger, Func<IEnumerable<TreeEntry>> Present, Dictionary<string,long> offsets)
    {
        foreach (var expected in row.Expected)
        {
            var pair = world.Definition(expected.Pair);
            var cloud = world.Accounts[pair.Id];
            Check.Require(cloud.Faults.PendingCount == 0 && cloud.DuringDownload == null && cloud.BeforeMove == null, row.Id + ": untriggered fault");
            TreeCompare.Equal(expected.PcTree, TreeCompare.Local(pair.LocalRoot), $"{pair.Id} local expected={TestHost.Versions(expected.PcTree)}");
            TreeCompare.Equal(expected.RemoteTree, TreeCompare.Remote(cloud, pair.RemoteRoot).Tree, $"{pair.Id} remote expected={TestHost.Versions(expected.RemoteTree)}");
            if (row.TurnSize != null && row.CheckNotices)
            {
                var notices = await world.Notices(pair.Id);
                Check.Require(notices.All(n => expected.Notices.Any(e => e.Cause == n.Cause)), $"Unexpected notices for {pair.Id}: {string.Join(",", notices)}");
                foreach (var file in Directory.EnumerateFiles(world.Disk.State, pair.Id + ResourceNames.LogNameSeparator + ResourceNames.LogPattern))
                    await foreach (var (line, valid) in new LogFiles().ReadAsync(file, offsets.GetValueOrDefault(file), new FileInfo(file).Length, SettingsParser.Load().LogReadBufferBytes, default))
                        if (valid && line != null && RunEvent.Parse(line[(line.IndexOf(LogLine.FieldSeparator) + 1)..]) is { Kind: RunEventKind.Effect } effect && Enum.TryParse<TextKey>(effect.Detail, out var cause)) notices.Add(new(effect.Path, cause));
                Check.Require(expected.Notices.All(notices.Contains), $"Missing notices for {pair.Id}: {string.Join(",", expected.Notices.Except(notices))}");
            }
        }
        var bin = Path.Combine(world.Disk.State, ResourceNames.RootBinFolder);
        var saved = Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories).Select(f => VersionLedger.Id(File.ReadAllBytes(f))) : [];
        ledger.AssertRecoverable(saved.Concat(Present().Where(e => e.Bytes != null).Select(e => VersionLedger.Id(e.Bytes!)))
            .Concat(world.Accounts.Values.SelectMany(c => c.History.Select(h => { using var rev = c.OpenRevision(h.Rev!); return Convert.ToHexString(SHA256.HashData(rev)); }))));
    }
    private static void Local(TestHost world, string root, Stimulus s)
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
            case RenameCase:
                var pair = world.Definition(s.Pair);
                var files = world.Disk.Files;
                files.Move(pair, s.Path, s.Target!, files.Read(pair, s.Path), caseOnly: true);
                var names = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!).Select(Path.GetFileName).ToArray();
                Check.Require(names.Contains(Path.GetFileName(destination), StringComparer.Ordinal), $"Native case rename missing: {s.Target}; actual=[{string.Join(",", names)}]"); return;
            case Move: if (dir) Directory.Move(file, destination); else File.Move(file, destination); return;
            case Delete: if (dir) Directory.Delete(file, true); else File.Delete(file); return;
            default: throw new NotSupportedException(s.Operation.ToString());
        }
        var now = world.Clock.GetUtcNow();
        var stamp = s.Modified ?? now;
        // Project the Windows unset sentinel onto the last signed 32-bit Unix second, beyond the comparison clock.
        bool unset = stamp == DateTimeOffset.FromFileTime(0);
        File.SetLastWriteTimeUtc(file, (unset ? DateTimeOffset.FromUnixTimeSeconds(int.MaxValue) : stamp).UtcDateTime);
        if (unset)
        {
            var native = File.GetLastWriteTimeUtc(file);
            Check.Require(TimeRules.Unreliable(native, TimeProvider.System.GetUtcNow()) && TimeRules.Unreliable(native, now), $"Native unset-time fixture read back trusted: {native:O}");
        }
    }
    private static void Remote(string root, FakeDropbox cloud, Stimulus s, TimeProvider clock)
    {
        var p = PathNames.RootedDropboxPath(root, s.Path); long stamp = (s.Modified ?? clock.GetUtcNow()).ToUnixTimeSeconds();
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
    private static List<TreeEntry>[] Trees(PairDef pair, FakeDropbox cloud) =>
        [TreeCompare.Local(pair.LocalRoot, true).ToList(), TreeCompare.Remote(cloud, pair.RemoteRoot).Tree];
}
