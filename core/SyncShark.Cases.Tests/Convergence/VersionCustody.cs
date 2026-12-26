using SyncShark.Core.Act;
using SyncShark.Core.Store;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>The versions a case's user is owed: each change goes through here, and at the end every version still owed must be recoverable.</summary>
internal sealed class VersionCustody(CaseContext context, CaseEngine engine)
{
    private readonly Dictionary<(string Pair, string Path), HashSet<(long FileId, string Digest)>> resident = [];
    private readonly Dictionary<string, Dictionary<string, long?>> custody = [];

    /// <summary>Starts with everything on both sides of a pair whose engine has not run yet.</summary>
    internal void Begin(RunningPair p)
    {
        p.Ledger.Observe([.. context.Entries(p, Side.Local), .. context.Entries(p, Side.Remote)]);
        Record(p);
    }

    /// <summary>Makes a user change; versions the user removed are no longer owed.</summary>
    internal void Change(RunningPair p, Stimulus edit)
    {
        var removes = edit.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.SafeSave or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile;
        var before = removes ? context.Entries(p, edit.Side) : [];
        bool Affected(TreeEntry e) => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(edit.Path));
        var untouched = removes ? before.Where(e => !Affected(e)).Concat(context.Entries(p, edit.Side == Side.Local ? Side.Remote : Side.Local)).ToArray() : [];
        // A settled remote delete or overwrite of a based resident file owes the old PC bytes to the bin.
        // Read only the pre-effect PC version; unrelated Dropbox history is not evidence of local custody.
        // Eligibility and file identity come from the last quiet point: a store read here would let the engine act between two user changes.
        if (edit.Side == Side.Remote && edit.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile && custody.TryGetValue(p.Def.Id, out var held)) {
            foreach (var e in untouched.Where(e => Affected(e) && e.Access == EntryAccess.Normal && e.Bytes != null)) {
                if (!held.TryGetValue(e.Path, out var fileId)) continue;
                var key = (p.Def.Id, e.Path);
                if (!resident.TryGetValue(key, out var versions)) resident[key] = versions = [];
                versions.Add((fileId ?? context.Pc.FileId(context.Pc.At(PathNames.Child(p.Root, e.Path))), VersionLedger.Id(e.Bytes!)));
            }
        }
        if (edit.Side == Side.Local && removes)
            foreach (var e in before.Where(Affected))
                if (e.Bytes != null && resident.TryGetValue((p.Def.Id,e.Path), out var versions)) versions.Remove((context.Pc.FileId(context.Pc.At(PathNames.Child(p.Root, e.Path))), VersionLedger.Id(e.Bytes)));
        // A local move or case rename carries the recorded versions to their new paths.
        if (edit is { Side: Side.Local, Operation: StimulusKind.Move or StimulusKind.RenameCase, Target: { } to } && custody.TryGetValue(p.Def.Id, out var moved))
            foreach (var path in moved.Keys.Where(k => PathNames.IsSelfOrUnderKey(PathNames.Key(k), PathNames.Key(edit.Path))).ToArray())
                if (moved.Remove(path, out var version)) moved[to + path[edit.Path.Length..]] = version;
        // Any other local change that is not an in-place edit may give the path a new file; its identity is read when it is owed.
        if (edit is { Side: Side.Local, Operation: not (StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.Move or StimulusKind.RenameCase) } && custody.TryGetValue(p.Def.Id, out var replaced))
            foreach (var path in replaced.Keys.Where(k => PathNames.IsSelfOrUnderKey(PathNames.Key(k), PathNames.Key(edit.Path))).ToArray())
                replaced[path] = null;
        if (edit.Side == Side.Local) context.Pc.Apply(p.Root, edit); else World.ChangeRemote(p.Account.User, p.Def.RemoteRoot, edit);
        if (removes)
            p.Ledger.UserRemoved(before.Where(Affected), untouched);
        if (edit.Bytes != null)
            p.Ledger.Observe([new(edit.Path, edit.Bytes)]);
    }

    /// <summary>At a quiet point: notes the PC files the store holds as based and resident, whose version a later remote delete or overwrite owes to the bin.</summary>
    internal void Record(RunningPair p)
    {
        Dictionary<string, long?> held = [];
        foreach (var e in context.Entries(p, Side.Local).Where(e => e.Access == EntryAccess.Normal && e.Bytes != null)) {
            var stored = engine.Db.Pairs.Find(p.Def.Id, PathNames.Key(e.Path));
            if (stored?.Base?.LocalFileId == null || stored.Local == null || LocalFacts.IsPointer(stored.Local)) continue;
            held[e.Path] = context.Pc.FileId(context.Pc.At(PathNames.Child(p.Root, e.Path)));
        }
        custody[p.Def.Id] = held;
    }

    /// <summary>Fails when a version is neither on a side, in Dropbox's history nor in the device's bin.</summary>
    internal void AssertRecoverable(RunningPair p, IReadOnlyList<TreeEntry> local, IReadOnlyList<TreeEntry> remote)
    {
        var recovered = local.Concat(remote).Where(v => v.Bytes != null).Select(v => VersionLedger.Id(v.Bytes!));
        var bin = context.Pc.RecoveredFiles().ToLookup(v => v.Digest, v => v.Path);
        var livePc = local.Where(v => v.Access == EntryAccess.Normal && v.Bytes != null).ToLookup(v => VersionLedger.Id(v.Bytes!), v => v.Path);
        foreach (var (key, versions) in resident.Where(x => x.Key.Pair == p.Def.Id))
            foreach (var (fileId, digest) in versions) {
                var original = PathNames.Child(p.Root, key.Path);
                Check.Require(bin[digest].Any(path => path == null || PathNames.Same(path, original)) ||
                    livePc[digest].Any(path => context.Pc.FileId(context.Pc.At(PathNames.Child(p.Root, path))) == fileId),
                    $"{context.Row.Id}: missing resident version in PC recycle bin: {key.Path} {digest}");
            }
        p.Ledger.AssertRecoverable(recovered.Concat(p.Account.History.Select(v =>
        {
            using var f = p.Account.OpenRevision(v.Rev!);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
        })).Concat(bin.Select(group => group.Key)));
    }
}
