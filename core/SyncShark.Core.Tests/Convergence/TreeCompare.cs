using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Convergence;

public sealed class TreeCompare
{
    internal static IEnumerable<TreeEntry> Local(string root,bool inFlight=false) {
        return Directory.Exists(root) ? Read(new DirectoryInfo(root).EnumerateFileSystemInfos()) : [];
        IEnumerable<TreeEntry> Read(IEnumerable<FileSystemInfo> entries) {
            foreach(var file in entries) {
                if(inFlight && StageNames.IsStage(file.Name)) continue;
                var name=Path.GetRelativePath(root,file.FullName).Replace(Path.DirectorySeparatorChar,'/');
                var dir=file is DirectoryInfo;
                TreeEntry entry;
                FileSystemInfo[]? children=null;
                try {
                    var attr=File.GetAttributes(file.FullName);
                    var access=PcUser.IsLink(file.FullName, attr) ? EntryAccess.ReparseLink : LocalFacts.IsOnlineOnlyAttributes(attr) ? EntryAccess.Placeholder : EntryAccess.Normal;
                    if(dir && access==EntryAccess.Normal) children=((DirectoryInfo)file).GetFileSystemInfos();
                    byte[]? bytes=dir ? null : [];
                    if(!dir && access==EntryAccess.Normal) {
                        using var input=File.Open(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
                        using var buffer=new MemoryStream(); input.CopyTo(buffer); bytes=buffer.ToArray();
                    }
                    entry=new(name,bytes,Access:access);
                } catch(IOException ex) when(inFlight && ex is FileNotFoundException or DirectoryNotFoundException) {
                    continue;
                } catch(Exception ex) when(ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & ushort.MaxValue) is 32 or 33) {
                    entry=new(name,dir ? null : [],Access:EntryAccess.Unreadable);
                }
                yield return entry;
                if(children!=null) foreach(var child in Read(children)) yield return child;
            }
        }
    }
    internal static (List<TreeEntry> Tree,string Cursor) Remote(FakeDropbox account,string root) {
        var snapshot=account.Snapshot(root);
        List<TreeEntry> tree=[];
        foreach(var row in snapshot.Entries) {
            var facts=row.Facts ?? throw new InvalidDataException(row.Path);
            byte[]? bytes=null;
            if(!facts.IsFolder) {
                using var source=account.OpenRevision(facts.Rev!);
                using var buffer=new MemoryStream();
                source.CopyTo(buffer);
                bytes=buffer.ToArray();
            }
            tree.Add(new(PathNames.RelativeUnderDropboxRoot(root,row.Path)!,bytes,Access:facts.Size<0 ? EntryAccess.Unreadable : EntryAccess.Normal));
        }
        return (tree,snapshot.Cursor);
    }
    internal static void Equal(IEnumerable<TreeEntry> expected,IEnumerable<TreeEntry> actual,string label) {
        var left = expected.ToDictionary(e=>e.Path,StringComparer.Ordinal);
        var right = actual.ToDictionary(e=>e.Path,StringComparer.Ordinal);
        Check.Require(left.Count==right.Count,$"{label}: expected [{string.Join(",",left.Keys)}], found [{string.Join(",",right.Keys)}]");
        foreach(var (path,e) in left) Check.Require(right.TryGetValue(path,out var a) && e.Access==a.Access && (e.Bytes is null ? a.Bytes is null : a.Bytes is not null && (a.Access==EntryAccess.Unreadable || e.Bytes.AsSpan().SequenceEqual(a.Bytes))), $"{label}: {path}");
    }
    internal static void Multiset<T>(IEnumerable<T> expected,IEnumerable<T> actual,string label) where T:notnull {
        var counts=expected.GroupBy(e=>e).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var item in actual) { Check.Require(counts.TryGetValue(item,out var n),$"{label}: unexpected {item}"); if(n==1) counts.Remove(item); else counts[item]=n-1; }
        Check.Require(counts.Count==0,$"{label}: missing {string.Join(",",counts)}");
    }
}
