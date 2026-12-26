using SyncShark.Cases.Tests.Fakes;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Carries out a row's steps: user changes, scripted faults, restarts and pair changes.</summary>
internal sealed class CaseSteps(CaseContext context, CaseEngine engine, LocalFaults faults, VersionCustody custody, SettleWait settle)
{
    private readonly Dictionary<(string, Fault), TaskCompletionSource> crashes = [];
    private readonly Dictionary<string, string> kills = [];
    private Exception? downloadEditError;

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

        if (key.Kind == FaultKind.Changed)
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
        if (key.Kind == FaultKind.LostAfterWrite)
        {
            bool crash = context.Row.Steps.OfType<Restart>().Any(r => r.Pair == p.Def.Id && r.Kind == RestartKind.CrashAfterMember && r.AtMember == key);
            if (crash)
                crashes[(p.Def.Id, key)] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            p.Account.AfterLostWrite = actual =>
            {
                if (actual != key)
                    return;
                p.Account.AfterLostWrite = null;
                if (f.OnFire is { } edit)
                    custody.Change(p, edit);
                if (crash)
                {
                    engine.Crash();
                    crashes[(p.Def.Id, key)].TrySetResult();
                }
            };
        }

        p.Account.Faults.Add(key);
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

        if (r.Kind == RestartKind.LoseCursor) await engine.LoseCursor(p);
        await engine.Restart();
    }

    /// <summary>Fails when a scripted fault, kill or edit did not happen, or an edit failed.</summary>
    internal void AssertFired()
    {
        Check.Require(!faults.Pending && kills.Count == 0 && engine.Pairs.Values.All(p => p.Account.Faults.PendingCount == 0 && p.Account.DuringDownload == null), "A scripted fault never fired");
        if (downloadEditError != null) throw new InvalidOperationException("Scripted download edit failed", downloadEditError);
    }
}
