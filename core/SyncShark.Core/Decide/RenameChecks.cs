using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>Decides the Dropbox renames that fix names Windows cannot use: the target a name notice asks to rename, and which renames of a
/// set may be sent. A Preview reads the host's records and a Confirm the turn's current records, through the same checks.</summary>
public static class RenameChecks
{
    /// <summary>The path a name notice refuses: the path its argument names when a move named another path, otherwise the notice's own path;
    /// null for any other reason.</summary>
    public static string? RefusedPath(string? reason, string? argument, string path) => reason == nameof(TextKey.FailNameForbidden) ? argument ?? path : null;
    private static string? RefusedPath(string? note, string path)
    {
        var (reason, argument) = SavedNotice.Read(note);
        return RefusedPath(reason, argument, path);
    }

    // Android refuses a name for its length alone, so a name Windows can use repairs nothing there.
    private static string? Target(string refused) => OperatingSystem.IsAndroid() ? null : WindowsNames.WindowsTarget(refused)?.Target;

    /// <summary>The rename a name notice asks for, with its target's recorded Dropbox id and the default new name; Swap gives its part its own
    /// replacement, or with no part gives every refused part that replacement. Null when the note names no path Windows refuses.</summary>
    public static Rename? Resolve(string noticePath, string? note, Func<string, ItemRow?> find, string? part = null, string? replacement = null)
    {
        if (RefusedPath(note, noticePath) is not { } refused || Target(refused) is not { } target) return null;
        return new(noticePath, nameof(TextKey.FailNameForbidden), target, find(PathNames.Key(target))?.Remote?.Id,
            WindowsNames.WindowsName(PathNames.Name(target), part == null ? replacement ?? WindowsNames.DefaultReplacement : WindowsNames.DefaultReplacement, part, replacement));
    }

    /// <summary>Each rename's refusal, or null with its target's row when it may be sent. A rename is kept only while its notice is visible,
    /// still holds its reason and still names this target, the records hold a Dropbox item at the target with the sent id, the new name is one
    /// segment Windows can use, and no other rename of the set and no recorded item has its target or new key. The PC copy a Dropbox rename to a
    /// name Windows refuses left at the old name is not another item while it is still the copy last synced with the target (its file id and the
    /// target's Dropbox id are the row's base) and Dropbox holds nothing there: the rename back pairs them again. visible finds a row's visible
    /// notice by path and find a row by key.</summary>
    public static IReadOnlyList<(RenameOutcome? Refusal, ItemRow? Target)> Check(IReadOnlyList<Rename> renames, Func<string, ItemRow?> visible, Func<string, ItemRow?> find)
    {
        var checkedRows = renames.Select(r =>
        {
            var key = PathNames.Key(r.Target);
            var notice = visible(r.NoticePath);
            var changed = r.Notice != nameof(TextKey.FailNameForbidden) || notice == null || RefusedPath(notice.LastError, notice.Path) is not { } refused ||
                Target(refused) is not { } named || PathNames.Key(named) != key;
            var target = changed ? null : find(key);
            changed |= target?.Remote is not { } remote || remote.Id != r.Id;
            RenameOutcome? refusal = changed ? RenameOutcome.Changed : WindowsNames.IsWindowsName(r.NewName) ? null : RenameOutcome.Unusable;
            return (Refusal: refusal, Target: target, Key: key, NewKey: NewKey(r));
        }).ToArray();
        var open = checkedRows.Where(c => c.Refusal == null).ToArray();
        var targets = open.GroupBy(c => c.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var names = open.GroupBy(c => c.NewKey).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. checkedRows.Select(c => c.Refusal == null && (targets.Contains(c.Key) || names.Contains(c.NewKey) || find(c.NewKey) is { } taken && (taken.Remote != null || taken.Local != null && !Counterpart(taken, c.Target)))
            ? ((RenameOutcome?)RenameOutcome.Clash, c.Target) : (c.Refusal, c.Target))];
    }

    /// <summary>The key a rename gives its target.</summary>
    public static string NewKey(Rename rename) => PathNames.Key(PathNames.Folder(rename.Target) + rename.NewName);

    private static bool Counterpart(ItemRow taken, ItemRow? target) =>
        taken is { Local: { } local, Base: { } synced } && synced.LocalFileId == local.FileId && synced.RemoteId == target?.Remote?.Id;
}
