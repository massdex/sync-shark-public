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
            var parts = selected.Path.Split('/');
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

    // Whether the item is left out of what is recorded, and whether a rule covers it; null for a download stage, which has no rule.
    internal static (bool Hidden,bool? Excluded) LeftOut(PathScope? scope,string path,bool folder)
    {
        if (!folder && StageNames.IsStage(PathNames.Name(path))) return (true,null);
        bool excluded = scope?.Excludes(path,null,folder) == true;
        return (excluded && scope!.Hides(path,null,folder),excluded); // A rule's own root is observed.
    }

    // Asks for the pin change when Explorer's mark differs from the rule, also for an item that is left out.
    internal static void MatchPin(PathScope? scope,string path,FileAttributes attrs,long id,bool? excluded,Action<string,long,bool>? reconcile)
    {
        if (reconcile!=null && excluded is {} covered && covered!=attrs.HasFlag(LocalFacts.Excluded) && scope?.InLocalBin(PathNames.Key(path))!=true) reconcile(path,id,covered);
    }

    private static void Visit((string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows) frame,PathScope? scope,bool nominate,Action<string,long,bool>? reconcile,Stack<SafeFileHandle> held,
        Stack<(string Path, SafeFileHandle Handle, IEnumerator<DirectoryEntryInfo> Rows)> frames,List<LocalSeen> seen,List<LocalSeen> unread)
    {
        var row = frame.Rows.Current; var child = PathNames.Child(frame.Path,row.Name);
        using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.ReadLocal,child);
        var folder = row.Attributes.HasFlag(FileAttributes.Directory);
        var (hidden,excluded) = LeftOut(scope,child,folder);
        MatchPin(scope,child,row.Attributes,row.FileId,excluded,reconcile);
        if (hidden) return;
        if (KnownSpecial(row)) seen.Add(new(child,LocalFacts.Unread(folder,Placeholders.Skip(row.Attributes,row.ReparseTag),row.FileId))); // Never followed.
        else try
        {
            // The listing is not enough: for a file with several names Windows brings the listed facts up to date only when the file is opened
            // (CreateHardLinkW, Remarks). Only the handle tells the number of names and what a placeholder is; a folder is opened to be listed.
            var handle = OpenListed(frame.Handle,row.Name,row.FileId,child,out var basic,out var skip,out var blocks,out var needsMark,folder,nominate);
            if (skip is not null)
            {
                handle.Dispose();
                if (scope != null) seen.Add(new(child,LocalFacts.Unread(folder,skip,row.FileId)));
                else if (blocks) unread.Add(new(child,LocalFacts.Unread(folder)));
            }
            else
            {
                // A rule root is recorded without descending.
                if (folder && scope?.IsRuleRoot(PathNames.Key(child)) != true) { held.Push(handle); frames.Push((child,handle,Enumerate(handle,null).GetEnumerator())); }
                else handle.Dispose();
                seen.Add(Observed(child,row,basic,folder,needsMark,nominate));
            }
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { unread.Add(new(child,LocalFacts.Unread(folder,listedId:row.FileId))); }
    }

    // One projection for both readers: full inventory and a ranged read must report the same size, time and mark need.
    private static LocalSeen Observed(string path,DirectoryEntryInfo row,DriveIdentity.ByHandleFileInformation basic,bool folder,bool needsMark,bool nominate)
    {
        var time = ((long)basic.LastWriteTime.dwHighDateTime << 32) | (uint)basic.LastWriteTime.dwLowDateTime;
        return new(path,new(folder,row.FileId,folder ? 0 : ((long)basic.FileSizeHigh << 32) | basic.FileSizeLow,
            folder ? 0 : DateTime.FromFileTimeUtc(time).Ticks,basic.FileAttributes),nominate && needsMark && basic.NumberOfLinks == 1);
    }
}
