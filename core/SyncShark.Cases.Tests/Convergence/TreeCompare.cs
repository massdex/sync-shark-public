using SyncShark.Cases.Tests.Fakes;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>Reads the Dropbox tree of a pair and compares trees entry by entry.</summary>
public sealed class TreeCompare
{
    internal static (List<TreeEntry> Tree, string Cursor) Remote(FakeDropbox account, string root)
    {
        var snapshot = account.Snapshot(root);
        List<TreeEntry> tree = [];
        foreach (var row in snapshot.Entries)
        {
            var facts = row.Facts ?? throw new InvalidDataException(row.Path);
            byte[]? bytes = null;
            if (!facts.IsFolder)
            {
                using var source = account.OpenRevision(facts.Rev!);
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                bytes = buffer.ToArray();
            }
            tree.Add(new(PathNames.RelativeUnderDropboxRoot(root, row.Path)!, bytes, Access: facts.Size < 0 ? EntryAccess.Unreadable : EntryAccess.Normal));
        }
        return (tree, snapshot.Cursor);
    }
    /// <summary>An entry's access and content ID, "/" for a folder; "absent" when there is none.</summary>
    internal static string Digest(TreeEntry? e) => e == null ? "absent" : e.Access + ":" + (e.Bytes == null ? "/" : VersionLedger.Id(e.Bytes));
    private static bool Same(TreeEntry e, TreeEntry? a) => a != null && e.Access == a.Access && (e.Bytes is null ? a.Bytes is null : a.Bytes is not null && (a.Access == EntryAccess.Unreadable || e.Bytes.AsSpan().SequenceEqual(a.Bytes)));
    /// <summary>The first path missing, extra or different on the actual side; null when the trees are equal.</summary>
    internal static string? Difference(IEnumerable<TreeEntry> expected, IEnumerable<TreeEntry> actual)
    {
        var left = expected.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var right = actual.ToDictionary(e => e.Path, StringComparer.Ordinal);
        return left.Keys.Union(right.Keys).FirstOrDefault(path => !left.TryGetValue(path, out var e) || !Same(e, right.GetValueOrDefault(path)));
    }
    internal static void Equal(IEnumerable<TreeEntry> expected, IEnumerable<TreeEntry> actual, string label)
    {
        var left = expected.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var right = actual.ToDictionary(e => e.Path, StringComparer.Ordinal);
        Check.Require(left.Count == right.Count, $"{label}: expected [{string.Join(",", left.Keys)}], found [{string.Join(",", right.Keys)}]");
        foreach (var (path, e) in left) Check.Require(Same(e, right.GetValueOrDefault(path)), $"{label}: {path}: expected {Digest(e)}, found {Digest(right.GetValueOrDefault(path))}");
    }
    internal static void Multiset<T>(IEnumerable<T> expected, IEnumerable<T> actual, string label) where T : notnull
    {
        var counts = expected.GroupBy(e => e).ToDictionary(g => g.Key, g => g.Count());
        foreach (var item in actual) { Check.Require(counts.TryGetValue(item, out var n), $"{label}: unexpected {item}"); if (n == 1) counts.Remove(item); else counts[item] = n - 1; }
        Check.Require(counts.Count == 0, $"{label}: missing {string.Join(",", counts)}");
    }
}
