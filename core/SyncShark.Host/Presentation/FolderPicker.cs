using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// Folder browsing every client shares: where the Dropbox folder picker starts and searches, which listed or found rows it shows,
/// and the order of any folder listing or Files list. Each client passes its own natural name order.
/// </summary>
public static class FolderPicker
{
    /// <summary>The account root from which the picker browses and searches Dropbox.</summary>
    public const string Location = "/";

    /// <summary>The Dropbox root a chosen folder gives the pair, from its path relative to the account root.</summary>
    public static string ChosenRoot(string relativePath) => "/" + relativePath;

    /// <summary>The search request for a query inside the picker's location.</summary>
    public static ItemSearch Search(string account, string location, string query) => new(account, location.Trim('/'), query);

    /// <summary>The rows of an account listing a client shows: those whose name is one path segment.</summary>
    public static IEnumerable<FolderChild> Listable(IEnumerable<FolderChild> rows) => rows.Where(c => PathNames.IsSingleSegment(c.Name));

    /// <summary>A found row's path relative to <paramref name="location"/>, or null when it is not a folder inside it.</summary>
    public static string? Found(FolderChild child, string location)
    {
        if (!child.IsFolder || !PathNames.IsSingleSegment(child.Name)) return null;
        var full = PathNames.RootedDropboxPath("/" + (child.Folder ?? ""), child.Name);
        return PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(location), full);
    }

    /// <summary>Search results in display order: by name, then by path.</summary>
    public static IEnumerable<T> ResultOrder<T>(IEnumerable<T> rows, Func<T, string> name, Func<T, string> path, IComparer<string> names) =>
        rows.OrderBy(name, names).ThenBy(path, names);

    /// <summary>A folder's children in display order: folders first, then by name.</summary>
    public static IEnumerable<FolderChild> ListOrder(IEnumerable<FolderChild> rows, IComparer<string> names) =>
        rows.Order(Comparer<FolderChild>.Create(FoldersFirst)).ThenBy(row => row.Name, names);

    /// <summary>The first key of every folder listing's order: a folder sorts before a file; 0 when both are the same kind.</summary>
    public static int FoldersFirst(FolderChild a, FolderChild b) => b.IsFolder.CompareTo(a.IsFolder);

    /// <summary>The order of two rows of a Files list: folders first and by name; files by <paramref name="value"/>, a missing one last, or by name
    /// when it is null. The direction turns the value and the name; equal names go by account ID, then by path.</summary>
    public static int CompareRows((FolderChild Item, string? Account, string Path) a, (FolderChild Item, string? Account, string Path) b,
        Func<FolderChild, long?>? value, bool descending, IComparer<string> names)
    {
        var folders = FoldersFirst(a.Item, b.Item);
        if (folders != 0) return folders;
        if (!a.Item.IsFolder && value != null)
        {
            var x = value(a.Item);
            var y = value(b.Item);
            if (x.HasValue != y.HasValue) return x.HasValue ? -1 : 1;
            var byValue = Nullable.Compare(x, y);
            if (byValue != 0) return descending ? -byValue : byValue;
        }
        var byName = names.Compare(a.Item.Name, b.Item.Name);
        if (byName == 0) byName = string.CompareOrdinal(a.Account, b.Account);
        if (byName == 0) byName = string.CompareOrdinal(a.Path, b.Path);
        return descending ? -byName : byName;
    }
}
