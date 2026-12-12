using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public sealed partial class World
{
    private sealed partial class Session
    {
        private async Task Step(CaseStep s)
        {
            ct.ThrowIfCancellationRequested();
            if (s is AddPair a)
                await Add(a.Configuration);
            else
            {
                var p = pairs[s.Pair];
                switch (s)
                {
                    case DuringDownload change:
                        p.Account.DuringDownload = () => {
                            p.Account.DuringDownload = null;
                            // A settle snapshot holding a descendant open can prevent a Windows directory rename.
                            lock (pc) {
                                try { Race(p, change.Edit); }
                                catch (Exception error) { downloadEditError = error; throw; }
                            }
                        };
                        break;
                    case KillAfterRecycle kill:
                        var file = pc.At(PathNames.Child(p.Root, kill.Path));
                        kills[kill.Pair] = file;
                        // Refusing the install keeps the engine's own recycle as its last effect; the next Restart kills it there.
                        p.Account.DuringDownload = () => { p.Account.DuringDownload = null; pc.DenyAddFile(Path.GetDirectoryName(file)!); };
                        break;
                    case BeforeRemoteMove move:
                        p.Account.BeforeMove = _ => { p.Account.BeforeMove = null; p.Account.User.Delete(PathNames.RootedDropboxPath(p.Def.RemoteRoot, move.Child)); };
                        break;
                    case CreateJunction junction:
                        pc.Junction(p.Root, junction.Path, junction.Target);
                        break;
                    case InjectFault f:
                        Arm(p, f);
                        break;
                    case Restart r:
                        await Reopen(p, r);
                        break;
                    case RemovePair:
                        await StopPair(s.Pair);
                        volume.Detach(s.Pair);
                        await db.Pairs.RemoveAsync(s.Pair, ct);
                        pairs.Remove(s.Pair);
                        break;
                    case TrimBin t:
                        await pc.Trim(t, ct);
                        break;
                    case Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc } x:
                        pc.Pin(p.Loop, x.Path, x.Operation == StimulusKind.KeepOnPc);
                        break;
                    case Stimulus { Operation: StimulusKind.OpenFile } x:
                        pc.Apply(p.Root, x);
                        break;
                    case Stimulus { Operation: StimulusKind.RegistrationLoss } x:
                        await Shutdown();
                        pc.Apply(p.Root, x);
                        await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                        break;
                    case Stimulus { Operation: StimulusKind.Reset }:
                        await Shutdown();
                        await pc.Reset(p.Def, p.Account, DatabaseFile, ct);
                        await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                        break;
                    case Stimulus x when x.Operation is StimulusKind.ReplaceRoot or StimulusKind.RestoreRoot or StimulusKind.AcceptRootsKeep or StimulusKind.AcceptRootsFirstSync:
                        await RootChange(p, x);
                        break;
                    case Stimulus { Operation: StimulusKind.Repair } x:
                        if (row.Expected.Single(e => e.Pair == x.Pair).RepairOnly is { Count: > 0 } waiting) {
                            await Settle();
                            var names = pc.Local(p.Def.LocalRoot).Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
                            foreach (var path in waiting) Check.Require(names.Contains(path), $"{row.Id}: {path} changed before Repair");
                        }
                        p.Loop.RequestRepair(string.IsNullOrEmpty(x.Path) ? null : x.Path);
                        break;
                    case Stimulus { Operation: StimulusKind.Retry } x:
                        await db.Pairs.RetryAsync(s.Pair, x.Path, ct);
                        break;
                    case Stimulus x when x.Operation is StimulusKind.AddExclusion or StimulusKind.RemoveExclusion or StimulusKind.SetIgnores:
                        var rules = (await db.Pairs.ListAsync(ct)).Single(d => d.Id == s.Pair).Rules;
                        var exclusion = new Exclusion(x.Path, Kept.Both, clock.GetUtcNow());
                        rules = x.Operation switch
                        {
                            StimulusKind.AddExclusion => rules with
                            {
                                Exclusions = [..rules.Exclusions, exclusion]
                            },
                            StimulusKind.RemoveExclusion => rules with
                            {
                                Exclusions = rules.Exclusions.Where(e => !PathNames.Same(e.Path, x.Path)).ToArray(),
                                FirstSyncs = [..rules.FirstSyncs, new(x.Path, FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, rules.Exclusions.FirstOrDefault(e => PathNames.Same(e.Path, x.Path))?.Since)]
                            },
                            _ => rules with
                            {
                                Ignores = IgnoreRule.ParseForEdit(x.Target ?? x.Path)
                            }
                        };
                        await p.Loop.UpdateRulesAsync(rules, x.Operation == StimulusKind.SetIgnores ? string.Empty : PathNames.Key(x.Path), ct);
                        break;
                    case Stimulus x:
                        if (x.Side == Side.Remote)
                            BlockNext(p, x.Path);
                        if (row.Random != null && x is { Side: Side.Local, Operation: StimulusKind.Edit or StimulusKind.SafeSave, Modified: null })
                        {
                            // A normal generated edit or safe save advances a provider-visible second; same-stamp edits have their own stimulus.
                            var tick = Task.Delay(TimeSpan.FromSeconds(1), clock, ct);
                            while (!tick.IsCompleted) clock.AdvanceToNextTimer();
                        }
                        Race(p, x);
                        if (x.Side == Side.Local)
                            BlockNext(p, x.Path);
                        break;
                    default:
                        throw new NotSupportedException(s.GetType().Name);
                }
            }

            if (s.Settle)
                await Settle();
            if (s is Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc or StimulusKind.RegistrationLoss or StimulusKind.Reset } action) {
                var path = PathNames.Child(pairs[s.Pair].Root, action.Path);
                var full = pc.At(path);
                bool cold = action.Operation is StimulusKind.FreeSpace or StimulusKind.RegistrationLoss;
                if (pc.Residency(full, cold) is { } reported)
                {
                    // Residency trace: what the platform reports for the file, what the store recorded, and where the loop is.
                    var row = db.Pairs.Find(s.Pair, PathNames.Key(action.Path));
                    throw new InvalidDataException($"{action.Operation}: wrong residency at {path}; {reported}" +
                        $"row local={row?.Local} base={row?.Base?.RemoteRev} error={row?.LastError} tries={row?.Tries} phase={pairs[s.Pair].Loop.Status.Phase}");
                }
            }
        }

        private void Arm(Pair p, InjectFault f)
        {
            var key = f.Fault;
            if (key.Kind is FaultKind.AccessDenied or FaultKind.FileInUse)
            {
                Check.Require(key.Member == 0 && key.Occurrence == 1, "Local faults target the next file operation");
                localFaults.Add(p.Def.Id, (key, null));
                return;
            }

            if (key.Kind == FaultKind.Changed)
                p.Account.RacingEdit = path =>
                {
                    p.Account.RacingEdit = null;
                    if (f.OnFire is { } edit)
                        Race(p, edit);
                    else
                    {
                        var rel = PathNames.RelativeUnderDropboxRoot(p.Def.RemoteRoot, path) ?? throw new InvalidDataException(path);
                        var target = TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
                        if (target.Any(e => PathNames.Same(e.Path, rel) && e.Bytes == null))
                            rel = PathNames.Child(rel, "concurrent");
                        var op = target.Any(e => PathNames.Same(e.Path, rel)) ? StimulusKind.Edit : StimulusKind.CreateFile;
                        Race(p, new(p.Def.Id, Side.Remote, op, rel, Bytes: System.Text.Encoding.UTF8.GetBytes("racing:" + path + ":" + key.Occurrence)));
                    }
                };
            if (key.Kind == FaultKind.LostAfterWrite)
            {
                bool crash = row.Steps.OfType<Restart>().Any(r => r.Pair == p.Def.Id && r.Kind == RestartKind.CrashAfterMember && r.AtMember == key);
                if (crash)
                    crashes[(p.Def.Id, key)] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                p.Account.AfterLostWrite = actual =>
                {
                    if (actual != key)
                        return;
                    p.Account.AfterLostWrite = null;
                    if (f.OnFire is { } edit)
                        Race(p, edit);
                    if (crash)
                    {
                        stop.Cancel();
                        crashes[(p.Def.Id, key)].TrySetResult();
                    }
                };
            }

            p.Account.Faults.Add(key);
        }

        // A user change: versions the user removed are no longer owed.
        private void Race(Pair p, Stimulus edit)
        {
            var removes = edit.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.SafeSave or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile;
            var before = removes ? SideEntries(p, edit.Side) : [];
            bool Affected(TreeEntry e) => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(edit.Path));
            var untouched = removes ? before.Where(e => !Affected(e)).Concat(SideEntries(p, edit.Side == Side.Local ? Side.Remote : Side.Local)).ToArray() : [];
            // A settled remote delete or overwrite of a based resident file owes the old PC bytes to the bin.
            // Read only the pre-effect PC version; unrelated Dropbox history is not evidence of local custody.
            // Eligibility and file identity come from the last quiet point: a store read here would let the engine act between two user changes.
            if (edit.Side == Side.Remote && edit.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile && custody.TryGetValue(p.Def.Id, out var held)) {
                foreach (var e in untouched.Where(e => Affected(e) && e.Access == EntryAccess.Normal && e.Bytes != null)) {
                    if (!held.TryGetValue(e.Path, out var fileId)) continue;
                    var key = (p.Def.Id, e.Path);
                    if (!resident.TryGetValue(key, out var versions)) resident[key] = versions = [];
                    versions.Add((fileId ?? pc.FileId(pc.At(PathNames.Child(p.Root, e.Path))), VersionLedger.Id(e.Bytes!)));
                }
            }
            if (edit.Side == Side.Local && removes)
                foreach (var e in before.Where(Affected))
                    if (e.Bytes != null && resident.TryGetValue((p.Def.Id,e.Path), out var versions)) versions.Remove((pc.FileId(pc.At(PathNames.Child(p.Root, e.Path))), VersionLedger.Id(e.Bytes)));
            // A local move or case rename carries the recorded versions to their new paths.
            if (edit is { Side: Side.Local, Operation: StimulusKind.Move or StimulusKind.RenameCase, Target: { } to } && custody.TryGetValue(p.Def.Id, out var moved))
                foreach (var path in moved.Keys.Where(k => PathNames.IsSelfOrUnderKey(PathNames.Key(k), PathNames.Key(edit.Path))).ToArray())
                    if (moved.Remove(path, out var version)) moved[to + path[edit.Path.Length..]] = version;
            // Any other local change that is not an in-place edit may give the path a new file; its identity is read when it is owed.
            if (edit is { Side: Side.Local, Operation: not (StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.Move or StimulusKind.RenameCase) } && custody.TryGetValue(p.Def.Id, out var replaced))
                foreach (var path in replaced.Keys.Where(k => PathNames.IsSelfOrUnderKey(PathNames.Key(k), PathNames.Key(edit.Path))).ToArray())
                    replaced[path] = null;
            Apply(p, edit);
            if (removes)
                p.Ledger.UserRemoved(before.Where(Affected), untouched);
            if (edit.Bytes != null)
                p.Ledger.Observe([new(edit.Path, edit.Bytes)]);
        }

        // At a quiet point: the PC files the store holds as based and resident, whose version a later remote delete or overwrite owes to the bin.
        private void RecordCustody(Pair p)
        {
            Dictionary<string, long?> held = [];
            foreach (var e in SideEntries(p, Side.Local).Where(e => e.Access == EntryAccess.Normal && e.Bytes != null)) {
                var stored = db.Pairs.Find(p.Def.Id, PathNames.Key(e.Path));
                if (stored?.Base?.LocalFileId == null || stored.Local == null || LocalFacts.IsPointer(stored.Local)) continue;
                held[e.Path] = pc.FileId(pc.At(PathNames.Child(p.Root, e.Path)));
            }
            custody[p.Def.Id] = held;
        }

        private void BlockNext(Pair p, string path)
        {
            if (localFaults.TryGetValue(p.Def.Id, out var fault) && fault.Path == null)
            {
                pc.Block(pc.At(PathNames.Child(p.Root, path)), fault.Fault);
                localFaults[p.Def.Id] = (fault.Fault, path);
            }
        }

        private void Heal(Pair p)
        {
            if (!localFaults.TryGetValue(p.Def.Id, out var fault) || fault.Path == null) return;
            // The reader catching up is not evidence the named I/O was tried. Wait for its recorded refusal.
            var cause = db.Pairs.Find(p.Def.Id, PathNames.Key(fault.Path))?.LastError?.Split('\t', 2)[0];
            bool refused = fault.Fault.Call == "Recycle"
                ? cause is nameof(TextKey.RecycleFailed) or nameof(TextKey.RecycleUnavailable) or nameof(TextKey.FailLocalInUseOrAccessDenied) or nameof(TextKey.FailLocalInUse)
                : cause is nameof(TextKey.FailLocalUnreadable) or nameof(TextKey.FailLocalInUse) or nameof(TextKey.FailLocalInUseOrAccessDenied);
            if (!refused) return;
            pc.Unblock(pc.At(PathNames.Child(p.Root, fault.Path)));
            localFaults.Remove(p.Def.Id);
        }

        private async Task RootChange(Pair p, Stimulus x)
        {
            if (x.Operation is StimulusKind.AcceptRootsKeep or StimulusKind.AcceptRootsFirstSync)
            {
                await StopPair(p.Def.Id);
                var ids = await SyncShark.Host.Host.ReadRootsAsync(pc.Files, p.Def.LocalRoot, p.Def.RemoteRoot, p.Account, ct);
                await db.Pairs.AcceptRootsAsync(p.Def, ids, x.Operation == StimulusKind.AcceptRootsKeep ? null : new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), ct);
                RestartLoop(p, (await db.Pairs.ListAsync(ct)).Single(d => d.Id == p.Def.Id));
                if (x.Operation == StimulusKind.AcceptRootsKeep)
                    pairs[p.Def.Id].Loop.RequestRepair();
                return;
            }

            var restore = x.Operation == StimulusKind.RestoreRoot;
            if (x.Side == Side.Remote)
            {
                var root = p.Def.RemoteRoot;
                var saved = root + "-original";
                if (restore)
                {
                    p.Account.User.Delete(root);
                    p.Account.User.Move(saved, root);
                }
                else
                {
                    p.Account.User.Move(root, saved);
                    p.Account.User.CreateFolder(root);
                }
            }
            else pc.ChangeRoot(p.Root, x);

            p.Loop.RequestRepair();
        }

        void Apply(Pair p, Stimulus x)
        {
            if (x.Side == Side.Local)
                pc.Apply(p.Root, x);
            else
                ChangeRemote(p.Account.User, p.Def.RemoteRoot, x);
        }

        List<TreeEntry> SideEntries(Pair p, Side side) => side == Side.Local ? pc.Local(p.Def.LocalRoot, inFlight: true).ToList() : TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
        List<TreeEntry> Entries(Pair p) => [..pc.Local(p.Def.LocalRoot, inFlight: true), ..TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree];
    }
}
