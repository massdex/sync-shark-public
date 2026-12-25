using SyncShark.Cases.Tests.Fakes;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>The device faults of a case: one per pair, set on the next changed path and lifted once the engine has recorded its refusal.</summary>
internal sealed class LocalFaults(CaseContext context, CaseEngine engine)
{
    private readonly Dictionary<string, (Fault Fault, string? Path)> armed = [];
    internal bool Pending => armed.Count != 0;

    internal void Arm(RunningPair p, Fault fault)
    {
        Check.Require(fault.Member == 0 && fault.Occurrence == 1, "Local faults target the next file operation");
        armed.Add(p.Def.Id, (fault, null));
    }

    internal void BlockNext(RunningPair p, string path)
    {
        if (armed.TryGetValue(p.Def.Id, out var fault) && fault.Path == null)
        {
            context.Pc.Block(context.Pc.At(PathNames.Child(p.Root, path)), fault.Fault);
            armed[p.Def.Id] = (fault.Fault, path);
        }
    }

    internal void Heal(RunningPair p)
    {
        if (!armed.TryGetValue(p.Def.Id, out var fault) || fault.Path == null) return;
        // The reader catching up is not evidence the named I/O was tried. Wait for its recorded refusal.
        var cause = engine.Db.Pairs.Find(p.Def.Id, PathNames.Key(fault.Path))?.LastError?.Split('\t', 2)[0];
        bool refused = fault.Fault.Call == "Recycle"
            ? cause is nameof(TextKey.RecycleFailed) or nameof(TextKey.RecycleUnavailable) or nameof(TextKey.FailLocalInUseOrAccessDenied) or nameof(TextKey.FailLocalInUse)
            : cause is nameof(TextKey.FailLocalUnreadable) or nameof(TextKey.FailLocalInUse) or nameof(TextKey.FailLocalInUseOrAccessDenied);
        if (!refused) return;
        context.Pc.Unblock(context.Pc.At(PathNames.Child(p.Root, fault.Path)));
        armed.Remove(p.Def.Id);
    }
}
