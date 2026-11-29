using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Convergence;

public sealed class TreeCompare
{
    internal static IEnumerable<TreeEntry> Local(string root) {
        return Walk(root);
        IEnumerable<TreeEntry> Walk(string folder) {
            foreach (var p in Directory.EnumerateFileSystemEntries(folder)) {
                var attributes = File.GetAttributes(p);
                var directory = attributes.HasFlag(FileAttributes.Directory);
                var link = attributes.HasFlag(FileAttributes.ReparsePoint);
                var offline = attributes.HasFlag(FileAttributes.Offline);
                var name = Path.GetRelativePath(root,p).Replace(Path.DirectorySeparatorChar,'/');
                yield return new(name,directory ? null : link || offline ? [] : File.ReadAllBytes(p),Access:link ? EntryAccess.ReparseLink : offline ? EntryAccess.Placeholder : EntryAccess.Normal);
                if (directory && !link && !offline) foreach (var entry in Walk(p)) yield return entry;
            }
        }
    }
    internal static async Task<(List<TreeEntry> Tree,string Cursor)> Remote(FakeDropbox account,string root,CancellationToken ct) {
        List<TreeEntry> tree = []; string? cursor = null;
        await foreach (var page in account.ListAsync(root,false,ct)) {
            cursor = page.Cursor;
            foreach (var row in page.Entries) {
                byte[]? bytes = null;
                if (row.Facts is { IsFolder:false } f) { using var source = account.OpenRevision(f.Rev!); using var copy = new MemoryStream(); source.CopyTo(copy); bytes = copy.ToArray(); }
                tree.Add(new(PathNames.RelativeUnderDropboxRoot(root,row.Path)!,bytes));
            }
        }
        return (tree,cursor ?? throw new InvalidDataException(root));
    }
    internal static void Equal(IEnumerable<TreeEntry> expected,IEnumerable<TreeEntry> actual,string label) {
        var left = expected.ToDictionary(e=>e.Path,StringComparer.Ordinal);
        var right = actual.ToDictionary(e=>e.Path,StringComparer.Ordinal);
        Check.Require(left.Count==right.Count,$"{label}: expected [{string.Join(",",left.Keys)}], found [{string.Join(",",right.Keys)}]");
        foreach(var (path,e) in left) Check.Require(right.TryGetValue(path,out var a) && e.Access==a.Access && (e.Bytes is null ? a.Bytes is null : a.Bytes is not null && e.Bytes.AsSpan().SequenceEqual(a.Bytes)), $"{label}: {path}");
    }
    internal static void Multiset<T>(IEnumerable<T> expected,IEnumerable<T> actual,string label) where T:notnull {
        var counts=expected.GroupBy(e=>e).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var item in actual) { Check.Require(counts.TryGetValue(item,out var n),$"{label}: unexpected {item}"); if(n==1) counts.Remove(item); else counts[item]=n-1; }
        Check.Require(counts.Count==0,$"{label}: missing {string.Join(",",counts)}");
    }
}
