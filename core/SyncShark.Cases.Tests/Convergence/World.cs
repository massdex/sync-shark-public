using SyncShark.Cases.Tests.Fakes;
using SyncShark.Cases.Tests.TestDoubles;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Runs shared convergence cases against one platform's device fixture and the fake Dropbox, on one deterministic clock.</summary>
public sealed class World(WorldKind kind, int seed, Func<FakeTimeProvider, IDeviceFixture> device)
{
    internal static void ChangeRemote(FakeDropboxUser user, string root, Stimulus s)
    {
        var p = PathNames.RootedDropboxPath(root, s.Path);
        switch (s.Operation)
        {
            case StimulusKind.ReplaceFileWithFolder:
                user.Delete(p);
                goto case StimulusKind.CreateFolder;
            case StimulusKind.CreateFolder:
                user.CreateFolder(p);
                break;
            case StimulusKind.ReplaceFolderWithFile:
                user.Account.ReplaceFolder(p,s.Bytes!,s.Modified?.ToUnixTimeSeconds()); break;
            case StimulusKind.CreateFile:
                user.Create(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Edit:
                user.Edit(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Move:
            case StimulusKind.RenameCase:
                user.Move(p, PathNames.RootedDropboxPath(root, PathNames.NormalizeRelative(s.Target!)));
                break;
            case StimulusKind.Delete:
                user.Delete(p);
                break;
            default:
                throw new InvalidDataException($"Not a remote operation: {s.Operation}");
        }
    }

    /// <summary>Runs one convergence case to its terminal state and reports whether it settled as expected.</summary>
    public async Task<bool> RunAsync(CaseRow row, CancellationToken ct)
    {
        Console.WriteLine($"case {row.Id}, seed {seed}");
        Check.Require(row.World == kind, row.Id);
        if (row.Random is { } family)
        {
            bool ran = true;
            foreach (var chosen in family.Seeds.DefaultIfEmpty(seed))
            {
                Console.WriteLine($"family {family.Family}, seed {chosen}");
                ran &= await RunOne(CaseGenerator.Generate(row, family.Family, chosen), chosen, ct);
            }
            return ran;
        }
        return await RunOne(row, seed, ct);
    }

    private async Task<bool> RunOne(CaseRow row, int caseSeed, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var pc = device(clock);
        if (!pc.CanRun(row)) return false;
        var context = new CaseContext(row, caseSeed, pc, clock, ct);
        var engine = new CaseEngine(context);
        var faults = new LocalFaults(context, engine);
        var custody = new VersionCustody(context, engine);
        var settle = new SettleWait(context, engine, faults, custody);
        var steps = new CaseSteps(context, engine, faults, custody, settle);
        try
        {
            await engine.Setup();
            foreach (var config in row.Setup.Pairs)
                await engine.Add(config, custody.Begin);
            if (row.Setup.Pairs.Any(s => s.BaseRows is null))
                await settle.Settle();
            if (row.TurnSize != null) foreach (var p in engine.Pairs.Values) p.Log.ResetBatch();
            foreach (var s in row.Steps)
            {
                if (context.OnlineOnly && s is Stimulus action)
                    Console.WriteLine($"{row.Id}: {action.Side} {action.Operation} {action.Path}");
                await steps.Step(s);
            }
            await settle.Settle();
            steps.AssertFired();
            await new EndCheck(context, engine, custody).Run();
            return true;
        }
        finally
        {
            await engine.Shutdown();
        }
    }
}
