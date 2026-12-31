using SyncShark.Cases.Tests.Fakes;
using SyncShark.Core.Store;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Carries out a row's steps: user changes, scripted faults, restarts and pair changes.</summary>
internal sealed class CaseSteps(CaseContext context, CaseEngine engine, LocalFaults faults, VersionCustody custody, SettleWait settle)
{
    private readonly Dictionary<(string, Fault), TaskCompletionSource> crashes = [];
    private readonly Dictionary<string, string> kills = [];
    private Exception? downloadEditError;
    private (Restart Stop, RemoteSeen[] Before)? interrupted;
    private bool namesBetween;
    private bool feedNotHeld;

    internal async Task Step(CaseStep s)
    {
        context.Ct.ThrowIfCancellationRequested();
        context.Clock.AdvanceSave();
        if (s is AddPair a)
            await engine.Add(a.Configuration, custody.Begin);
        else
        {
            var p = engine.Pairs[s.Pair];
            switch (s)
            {
                case DuringDownload change:
                    p.Account.DuringDownload = () => {
                        p.Account.DuringDownload = null;
                        // A settle snapshot holding a descendant open can prevent a Windows directory rename.
                        lock (context.Pc) {
                            try { custody.Change(p, change.Edit); }
                            catch (Exception error) { downloadEditError = error; throw; }
                        }
                    };
                    break;
                case KillAfterRecycle kill:
                    var file = context.Pc.At(PathNames.Child(p.Root, kill.Path));
                    kills[kill.Pair] = file;
                    // Refusing the install keeps the engine's own recycle as its last effect; the next Restart kills it there.
                    p.Account.DuringDownload = () => { p.Account.DuringDownload = null; context.Pc.DenyAddFile(Path.GetDirectoryName(file)!); };
                    break;
                case BeforeRemoteMove move:
                    p.Account.BeforeMove = _ => { p.Account.BeforeMove = null; p.Account.User.Delete(PathNames.RootedDropboxPath(p.Def.RemoteRoot, move.Child)); };
                    break;
                case CreateJunction junction:
                    context.Pc.Junction(p.Root, junction.Path, junction.Target);
                    break;
                case InjectFault f:
                    Arm(p, f);
                    break;
                case Restart r:
                    await Reopen(p, r);
                    break;
                case RemovePair:
                    await engine.Remove(s.Pair);
                    break;
                case TrimBin t:
                    await context.Pc.Trim(t, context.Ct);
                    break;
                case Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc } x:
                    context.Pc.Pin(p.Loop, x.Path, x.Operation == StimulusKind.KeepOnPc);
                    break;
                case Stimulus { Operation: StimulusKind.OpenFile } x:
                    context.Pc.Apply(p.Root, x);
                    break;
                case Stimulus { Operation: StimulusKind.RegistrationLoss } x:
                    await engine.Shutdown();
                    context.Pc.Apply(p.Root, x);
                    await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                    break;
                case Stimulus { Operation: StimulusKind.Reset }:
                    await engine.Shutdown();
                    await engine.Within("the host's first-sync command finished", token => context.Pc.Reset(p.Def, p.Account, engine.DatabaseFile, token).WaitAsync(token));
                    await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                    break;
                case Stimulus { Operation: StimulusKind.Repair } x:
                    if (context.Row.Expected.Single(e => e.Pair == x.Pair).RepairOnly is { Count: > 0 } waiting) {
                        await settle.Settle();
                        var names = context.Pc.Local(p.Def.LocalRoot).Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
                        foreach (var path in waiting) Check.Require(names.Contains(path), $"{context.Row.Id}: {path} changed before Repair");
                    }
                    p.Loop.RequestRepair();
                    break;
                case Stimulus x when x.Operation is StimulusKind.AddExclusion or StimulusKind.RemoveExclusion or StimulusKind.SetIgnores:
                    await ChangeScope(p, x);
                    break;
                case Stimulus x:
                    await UserChange(p, x);
                    break;
                default:
                    throw new NotSupportedException(s.GetType().Name);
            }
        }

        if (s.Settle)
            await settle.Settle();
        if (s is Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc or StimulusKind.RegistrationLoss or StimulusKind.Reset } action)
            CheckResidency(action);
    }

    private Task ChangeScope(RunningPair p, Stimulus x)
    {
        var exclusion = new Exclusion(x.Path, Kept.Both, context.Clock.GetUtcNow());
        return engine.Within("the rules were saved", token => p.Loop.UpdateRulesAsync(r => x.Operation switch
        {
            StimulusKind.AddExclusion => r with
            {
                Exclusions = [..r.Exclusions, exclusion]
            },
            StimulusKind.RemoveExclusion => r with
            {
                Exclusions = r.Exclusions.Where(e => !PathNames.Same(e.Path, x.Path)).ToArray(),
                FirstSyncs = [..r.FirstSyncs, new(x.Path, FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, r.Exclusions.FirstOrDefault(e => PathNames.Same(e.Path, x.Path))?.Since)]
            },
            _ => r with
            {
                Ignores = IgnoreRule.ParseForEdit(x.Target ?? x.Path)
            }
        }, token));
    }

    private async Task UserChange(RunningPair p, Stimulus x)
    {
        if (x.Side == Side.Remote)
            faults.BlockNext(p, x.Path);
        if (context.Row.Random != null && x is { Side: Side.Local, Operation: StimulusKind.Edit or StimulusKind.SafeSave, Modified: null })
        {
            // A normal generated edit or safe save advances a provider-visible second; same-stamp edits have their own stimulus.
            await engine.Within("the fake clock advanced one second", token =>
            {
                var tick = Task.Delay(TimeSpan.FromSeconds(1), context.Clock, token);
                while (!tick.IsCompleted) context.Clock.AdvanceToNextTimer();
                return tick;
            });
        }
        custody.Change(p, x);
        if (x.Side == Side.Local)
            faults.BlockNext(p, x.Path);
    }

    // What the platform reports for the file, what the store recorded, and where the loop is.
    private void CheckResidency(Stimulus action)
    {
        var p = engine.Pairs[action.Pair];
        var path = PathNames.Child(p.Root, action.Path);
        bool cold = action.Operation is StimulusKind.FreeSpace or StimulusKind.RegistrationLoss;
        if (context.Pc.Residency(context.Pc.At(path), cold) is not { } reported) return;
        var row = engine.Db.Pairs.Find(action.Pair, PathNames.Key(action.Path));
        throw new InvalidDataException($"{action.Operation}: wrong residency at {path}; {reported}" +
            $"row local={row?.Local} base={row?.Base?.RemoteRev} error={row?.LastError} tries={row?.Tries} phase={p.Loop.Status.Phase}");
    }

    private void Arm(RunningPair p, InjectFault f)
    {
        var key = f.Fault;
        if (key.Kind == FaultKind.AccessDenied)
        {
            faults.Arm(p, key);
            return;
        }

        if (key.Kind is FaultKind.Changed or FaultKind.EditedOnTheWay)
            p.Account.RacingEdit = path =>
            {
                p.Account.RacingEdit = null;
                if (f.OnFire is { } edit)
                    custody.Change(p, edit);
                else
                {
                    var rel = PathNames.RelativeUnderDropboxRoot(p.Def.RemoteRoot, path) ?? throw new InvalidDataException(path);
                    var target = TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
                    if (target.Any(e => PathNames.Same(e.Path, rel) && e.Bytes == null))
                        rel = PathNames.Child(rel, "concurrent");
                    var op = target.Any(e => PathNames.Same(e.Path, rel)) ? StimulusKind.Edit : StimulusKind.CreateFile;
                    custody.Change(p, new(p.Def.Id, Side.Remote, op, rel, Bytes: System.Text.Encoding.UTF8.GetBytes("racing:" + path + ":" + key.Occurrence)));
                }
            };
        if (key.Kind == FaultKind.ReadBetweenRenames)
            ReadBetween(p, f.OnFire);
        if (key.Kind == FaultKind.LostAfterWrite)
        {
            var crash = context.Row.Steps.OfType<Restart>().FirstOrDefault(r => r.Pair == p.Def.Id && r.Kind == RestartKind.CrashAfterMember && r.AtMember == key);
            if (crash != null)
            {
                crashes[(p.Def.Id, key)] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (crash.InterruptedRename != null)
                {
                    p.Log.ResetBatch();
                    interrupted = (crash, p.Account.Snapshot(p.Def.RemoteRoot).Entries);
                }
            }
            p.Account.AfterLostWrite = actual =>
            {
                if (actual != key)
                    return;
                p.Account.AfterLostWrite = null;
                if (f.OnFire is { } edit)
                    custody.Change(p, edit);
                if (crash != null)
                {
                    engine.Crash();
                    crashes[(p.Def.Id, key)].TrySetResult();
                }
            };
        }

        p.Account.Faults.Add(key);
    }

    // Dropbox tells the feed of the first rename. The second one is sent once the feed is known to stand before the lock: it went on from there and did not ask for the change.
    private void ReadBetween(RunningPair p, Stimulus? edit)
    {
        RecordNamesBetween();
        feedNotHeld = true;
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        p.Account.BeforeChangeTold = told =>
        {
            // Told of no change, the feed waits again inside SetResult. That wait is answered at once, so the feed goes on in the same call until it has asked or has to wait.
            var thread = Environment.CurrentManagedThreadId;
            var asked = p.Account.ChangesAsked;
            var wentOn = false;
            p.Account.BeforeChangeTold = _ => wentOn = Environment.CurrentManagedThreadId == thread;
            told.SetResult(false);
            p.Account.BeforeChangeTold = null;
            held.SetResult(wentOn && p.Account.ChangesAsked == asked);
        };
        p.Account.BetweenRenames = async token =>
        {
            feedNotHeld = !await held.Task.WaitAsync(token);
            if (edit != null) custody.Change(p, edit);
        };
    }

    // From here on the store keeps a list of each path of Dropbox that is stored under a name in between, also if it is gone again a moment later.
    private void RecordNamesBetween()
    {
        using var c = engine.Db.Connect();
        using var cmd = c.Connection.CreateCommand();
        cmd.CommandText = string.Join(';', new[] { "INSERT", "UPDATE" }.Select(change => $"CREATE TRIGGER between_{change} AFTER {change} ON item WHEN new.remote_exists=1 AND new.key||'/'||coalesce(new.remote_name,'') LIKE '%{SettingsParser.Load().CaseRenameSuffix}%' BEGIN INSERT INTO between_renames VALUES(new.path); END")
            .Prepend("CREATE TABLE between_renames(path TEXT)"));
        cmd.ExecuteNonQuery();
        namesBetween = true;
    }

    private void RequireNoNameBetween()
    {
        if (!namesBetween) return;
        using var c = engine.Db.Connect();
        using var cmd = c.Connection.CreateCommand();
        cmd.CommandText = "SELECT group_concat(path,', ') FROM (SELECT DISTINCT path FROM between_renames)";
        Check.Require(cmd.ExecuteScalar() is DBNull, $"{context.Row.Id}: stored under the name in between: {cmd.ExecuteScalar()}");
    }

    private static void CheckIds(RunningPair p, RemoteSeen[] before, Stimulus rename, string target, string? deleted = null)
    {
        var root = p.Def.RemoteRoot;
        var from = PathNames.RootedDropboxPath(root, rename.Path);
        var to = PathNames.RootedDropboxPath(root, target);
        var ids = p.Account.Snapshot(root).Entries.ToDictionary(e => e.Path, e => e.Facts!.Id);
        Check.Require(before.Any(e => e.Path == from), $"Missing source {from}");
        foreach (var entry in before)
        {
            var path = to + entry.Path[from.Length..];
            if (deleted != null && path == PathNames.RootedDropboxPath(root, deleted)) continue;
            Check.Require(ids.GetValueOrDefault(path) == entry.Facts!.Id, $"The rename replaced {entry.Path} at {path}");
        }
    }

    // Run one turn before the journal reaches its end, without relying on a race with the volume reader.
    private async Task HeldTurn(RunningPair p, Stimulus rename, Stimulus addition, bool cut, bool refusedName)
    {
        var ct = context.Ct;
        var pair = p.Def;
        await using var db = await Db.OpenAsync(engine.DatabaseFile, ct, context.Clock, context.Pc.Files);
        var folder = rename.Target!;
        var file = addition.Path;
        LocalSeen Seen(string path) => new(path, context.Pc.Files.Read(pair, path));
        await db.Observed.ApplyLocalAsync(pair.Id, [Seen(folder), Seen(file)], null, ct);
        var cursor = (await db.Observed.RemoteCursorAsync(pair.Id, ct))!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var storing = new SemaphoreSlim(1);
        var feed = new Core.RemoteFeed.RemoteFeed(pair, p.Account, db.Observed, storing);
        try
        {
            await feed.RunAsync(cursor, () =>
            {
                if (feed.CaughtUp) stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && stop.IsCancellationRequested) { }
        var settings = SettingsParser.Load();
        var scope = new PathScope(pair);
        var actor = new Core.Act.Actor(pair, () => scope, db.Observed, db.Base, context.Pc.Files, p.Account, p.Account,
            settings, p.Log, context.Clock, () => throw new InvalidOperationException());
        ItemRow Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path))!;
        Step Decide(string path) => Core.Decide.Decider.For(new(Row(path), null, context.Clock.GetUtcNow(), null,
            false, null, p.Account.Clock, settings.CaseRenameSuffix));
        Step[] steps = [Decide(folder), Decide(file)];
        Check.Require(steps is [{ Op: Op.RenameCaseRemote }, { Op: Op.Upload }], "Expected a rename and an upload");
        Check.Require(await actor.RunAsync(steps, feedsCaughtUp: false, ct), "Rename not held");
        var child = Row(file);
        Check.Require(child.LastError == null && (child.Remote == null) == cut, "Wrong upload while the rename waited");
        if (!refusedName) return;
        // A later batch can contain the child alone after Dropbox has refused the parent name.
        const string refused = nameof(TextKey.FailDropboxNameRejected);
        var parent = Row(folder);
        await db.Base.RecordAsync(pair.Id, [new(parent, RecordKind.Failed, parent.Local, parent.Remote, null, refused, 0)], ct);
        await actor.RunAsync([Decide(file)], true, ct);
        Check.Require(Row(file) is { Remote: null, LastError: refused }, "Child lost the folder's refusal in a later batch");
        await actor.RunAsync([Decide(folder), Decide(file)], true, ct);
        Check.Require(Row(file) is { Remote: not null, LastError: null }, "Upload did not go in the rename batch");
    }

    private async Task Reopen(RunningPair p, Restart r)
    {
        if (kills.Remove(p.Def.Id, out var killed))
        {
            // Timers run until the download starts; after it no retry may run before the recycle the kill waits for.
            await engine.Within("the engine recycled " + killed, async token =>
            {
                while (p.Account.DuringDownload != null || File.Exists(killed))
                {
                    token.ThrowIfCancellationRequested();
                    await engine.Progress(timers: p.Account.DuringDownload != null);
                }
            });
            try { await engine.Shutdown(); }
            finally { context.Pc.Unblock(Path.GetDirectoryName(killed)!); }
        }
        if (r.Kind == RestartKind.CrashAfterMember)
        {
            var fired = crashes[(p.Def.Id, r.AtMember!)].Task;
            await engine.Within($"the scripted crash {r.AtMember} fired", async token =>
            {
                while (!fired.IsCompleted)
                {
                    token.ThrowIfCancellationRequested();
                    await engine.Progress(timers: true);
                }
            });
        }

        if (interrupted is { } cut && r.InterruptedRename is { } rename)
        {
            CheckIds(p, cut.Before, rename, PathNames.CaseRenamePath(rename.Path, SettingsParser.Load().CaseRenameSuffix));
            if (r.Paused) await engine.Db.Pairs.SetPausedAsync([r.Pair], true, context.Ct);
            if (r.Walk) await engine.LoseCursor(p);
            await engine.Shutdown();
            if (r.WhileClosed is { } change) custody.Change(p, change);
            if (p.Def.Rules.Exclusions.Count != 0)
                p.Account.PageSize = r.OnePage ? cut.Before.Length * 2 : cut.Before.Length;
            if (r.Paused)
            {
                await using var db = await Db.OpenAsync(engine.DatabaseFile, context.Ct, context.Clock, context.Pc.Files);
                Check.Require(db.Pairs.Find(r.Pair)!.Rules.Paused, "The pause was lost");
                context.Clock.AdvanceSave();
                await db.Pairs.SetPausedAsync([r.Pair], false, context.Ct);
            }
        }
        if (r.FeedBehind)
        {
            if (r.Kind == RestartKind.Clean)
            {
                await engine.Shutdown();
                p.Log.ResetBatch();
                custody.Change(p, r.InterruptedRename!);
                custody.Change(p, r.WhileClosed!);
            }
            await HeldTurn(p, r.InterruptedRename!, r.WhileClosed!, interrupted != null, r.RefusedName);
        }
        if (r.Kind == RestartKind.LoseCursor) await engine.LoseCursor(p);
        if (!r.Walk && interrupted?.Stop == r) p.Log.Batch!.SessionStarts();
        await engine.Restart();
    }

    /// <summary>Fails when a scripted fault, kill or edit did not happen, an edit failed, the feed did not wait between two renames, or the name in between was stored.</summary>
    internal void AssertFired()
    {
        Check.Require(!faults.Pending && kills.Count == 0 && engine.Pairs.Values.All(p => p.Account.Faults.PendingCount == 0 && p.Account.DuringDownload == null), "A scripted fault never fired");
        if (downloadEditError != null) throw new InvalidOperationException("Scripted download edit failed", downloadEditError);
        Check.Require(!feedNotHeld, $"{context.Row.Id}: between the renames the feed was not seen to wait for the lock");
        if (interrupted is { } cut && cut.Stop.InterruptedRename is { } rename)
        {
            var p = engine.Pairs[rename.Pair];
            var change = cut.Stop.WhileClosed;
            var target = change is { Operation: StimulusKind.RenameCase } ? change.Target : rename.Target;
            CheckIds(p, cut.Before, rename, target!, change is { Operation: StimulusKind.Delete } ? change.Path : null);
            var batch = p.Log.Batch!;
            Check.Require(batch.RejectedStage == null || cut.Stop.Walk && !batch.DropboxListed, "Unexpected Repair");
            Check.Require(batch.Moves.FirstOrDefault()?.Operation == Op.RenameCaseRemote, "A child changed before the folder rename");
        }
        RequireNoNameBetween();
    }
}
