using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

public static partial class LocalWalk
{
    private static string Start(SafeFileHandle root,string pcRoot,PathScope? scope,LocalSeen? selected,Stack<SafeFileHandle> held,
        Stack<(string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows)> frames)
    {
        var dir = root; var path = string.Empty;
        if (selected != null)
        {
            var parts = PathNames.NormalizeRelative(selected.Path).Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var row = Named(dir,parts[i]) ?? throw new ChangedUnderneathException(selected.Path);
                path = PathNames.Child(path, row.Name);
                if (scope?.Hides(path, null, true) == true) throw new ChangedUnderneathException(path);
                dir = OpenListed(dir,row.Name,row.FileId,path,out _,out var skip,out _,out _); held.Push(dir);
                if (skip is not null) throw new ChangedUnderneathException(path);
                if (i == parts.Length - 1 && row.FileId != selected.Facts?.FileId) throw new ChangedUnderneathException(path);
            }
        }
        frames.Push((path,dir,Enumerate(dir,string.IsNullOrEmpty(path) && scope is not null ? pcRoot : null).GetEnumerator()));
        return path;
    }

    internal static bool LeftOut(PathScope? scope,string path,FileAttributes attrs,long id,Action<string,long,bool>? reconcile)
    {
        bool folder = attrs.HasFlag(FileAttributes.Directory);
        if (!folder && StageNames.IsStage(PathNames.Name(path))) return true;
        bool excluded = scope?.Excludes(path,null,folder) == true;
        if (reconcile!=null && excluded!=attrs.HasFlag(LocalFacts.Excluded) && scope?.InLocalBin(PathNames.Key(path))!=true) reconcile(path,id,excluded);
        return excluded && scope!.Hides(path,null,folder); // A rule's own root is observed.
    }

    private static void Visit((string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows) frame,PathScope? scope,bool nominate,Action<string,long,bool>? reconcile,Stack<SafeFileHandle> held,
        Stack<(string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows)> frames,List<LocalSeen> seen,List<(string,bool)> unread)
    {
        var row = frame.Rows.Current; var child = PathNames.Child(frame.Path,row.Name);
        using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.ReadLocal,child);
        var folder = row.Attributes.HasFlag(FileAttributes.Directory);
        if (LeftOut(scope,child,row.Attributes,row.FileId,reconcile)) return;
        if (KnownSpecial(row)) seen.Add(new(child,LocalFacts.Unread(folder,Placeholders.Skip(row.Attributes,row.ReparseTag)))); // Never followed.
        else try
        {
            var handle = OpenListed(frame.Handle,row.Name,row.FileId,child,out var basic,out var skip,out var blocks,out var needsMark,folder,nominate);
            if (skip is not null)
            {
                handle.Dispose();
                if (scope != null) seen.Add(new(child,LocalFacts.Unread(folder,skip)));
                else if (blocks) unread.Add((child,folder));
            }
            else
            {
                // A rule root is recorded without descending.
                if (folder && scope?.IsRuleRoot(PathNames.Key(child)) != true) { held.Push(handle); frames.Push((child,handle,Enumerate(handle,null).GetEnumerator())); }
                else handle.Dispose();
                seen.Add(Observed(child,row,basic,folder,needsMark,nominate));
            }
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { unread.Add((child,folder)); }
    }

    // One projection for both readers: full inventory and a ranged read must report the same size, time and mark need.
    private static LocalSeen Observed(string path,DirectoryEntryInfo row,DriveIdentity.ByHandleFileInformation basic,bool folder,bool needsMark,bool nominate)
    {
        var time = ((long)basic.LastWriteTime.dwHighDateTime << 32) | (uint)basic.LastWriteTime.dwLowDateTime;
        return new(path,new(folder,row.FileId,folder ? 0 : ((long)basic.FileSizeHigh << 32) | basic.FileSizeLow,
            folder ? 0 : DateTime.FromFileTimeUtc(time).Ticks,basic.FileAttributes),nominate && needsMark && basic.NumberOfLinks == 1);
    }
}
