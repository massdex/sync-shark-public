using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed class Render
{
    public static async Task Notice(Notice notice, PairDef pair, IObservedStore items, TextWriter output, CancellationToken ct)
    {
        var path = notice.Path ?? pair.Name;
        var known = Enum.TryParse<TextKey>(notice.Error, out var key) && key.ToString() == notice.Error && Enum.IsDefined(key);
        var reason = known ? Text.Get(key, (TextArg.Path, path), (TextArg.Account, pair.ConnectionId),
            (TextArg.Message, notice.Argument ?? "")) : notice.Error;
        if (known && key == TextKey.FailLocalInUse && !string.IsNullOrWhiteSpace(notice.Argument))
            reason = Text.Get(TextKey.FileHolderKnown, (TextArg.Message, reason), (TextArg.Holder, notice.Argument!));
        await output.WriteLineAsync((path + ": " + reason).AsMemory(), ct);
        if (!known || key != TextKey.InfoFolderKept || notice.Path == null) return;
        var root = PathNames.Key(path);
        await foreach (var row in items.SubtreeAsync(pair.Id, root, ct))
            if (row.Key != root && (row.Local != null || row.Remote != null)) await output.WriteLineAsync(row.Path.AsMemory(), ct);
        foreach (var rule in pair.Rules.Exclusions.Where(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), root)))
            await output.WriteLineAsync(CommandText.Excluded(rule).AsMemory(), ct);
    }
}
