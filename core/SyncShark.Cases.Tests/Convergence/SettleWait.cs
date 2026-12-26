namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Decides when a case has come to rest: every pair idle, both feeds read to their heads, nothing due, twice in a row.</summary>
internal sealed class SettleWait(CaseContext context, CaseEngine engine, LocalFaults faults, VersionCustody custody)
{
    internal async Task Settle()
    {
        var producers = Task.WhenAny(engine.Tasks);
        async Task CheckProducers() {
            var stopped = await producers;
            await stopped;
            throw new InvalidOperationException($"{context.Row.Id}, seed {context.Seed}: observer or pair loop stopped during settle");
        }
        string? previous = null;
        bool stable = false;
        long samples = 0;
        var made = engine.Volume.Head();
        await engine.Within("settled", async token =>
        {
            // Hold fake time until the local changes preceding this settle have been observed.
            var reached = Task.WhenAll(engine.Pairs.Values.Select(p => engine.Volume.ReachedAsync(p.Def.Id, made)));
            await Task.WhenAny(reached, producers).WaitAsync(token);
            if (producers.IsCompleted) await CheckProducers();
            await reached;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var head = engine.Volume.Head();
                if (producers.IsCompleted) await CheckProducers();
                bool quiet = true;
                bool trace = context.OnlineOnly && System.Numerics.BitOperations.IsPow2(++samples);
                var signature = new List<string>();
                foreach (var p in engine.Pairs.Values)
                {
                    var status = p.Loop.Status;
                    signature.Add($"{status}:{p.Log.Count}");
                    if (trace) Console.WriteLine($"settle {samples}: {status.Phase}, events={p.Log.Count}");
                    if (status.Phase != PairPhase.Idle) { quiet = false; continue; }
                    var cursor = p.Account.HeadCursor(p.Def.RemoteRoot);
                    signature.Add(cursor);
                    var caught = engine.Volume.CaughtUp(p.Def.Id, head) && await engine.Db.Observed.RemoteCursorAsync(p.Def.Id, token) == cursor;
                    if (trace && !caught) Console.WriteLine("settle: awaiting feed cursor");
                    quiet &= caught;
                    if (caught) faults.Heal(p);
                    HashSet<string>? failures = null;
                    if (context.Row.Expected.Any(e => e.Pair == p.Def.Id && e.State == EndState.Failing))
                        await foreach (var notice in engine.Db.Notices.NoticesAsync(p.Def.Id, token))
                            if (notice.Path != null && NoticeKeys.NotSynced(notice.Error)) (failures ??= []).Add(PathNames.Key(notice.Path));
                    await foreach (var dirty in engine.Db.Observed.DirtyKeysAsync(p.Def.Id, token))
                        if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && failures?.Contains(dirty.Key) != true) {
                            quiet = false;
                            if (trace) Console.WriteLine($"settle: outstanding {dirty.Key}, next={dirty.NextTryMs}");
                        }
                    quiet &= ReferenceEquals(p.Loop.Status, status) && cursor == p.Account.HeadCursor(p.Def.RemoteRoot);
                }

                string current = string.Join("\n", signature);
                if (previous == current)
                {
                    if (quiet && stable) {
                        foreach (var p in engine.Pairs.Values) custody.Record(p);
                        return;
                    }
                    context.Clock.AdvanceToNextTimer();
                }

                previous = current;
                stable = quiet;
                await Task.Yield();
            }
        }, $"localTarget={made}");
    }
}
