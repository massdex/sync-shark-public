using System.Security.Cryptography;
using System.Text.Json;

namespace SyncShark.Core.Act;

/// <summary>Binds an explicit permanent delete to the recycle refusal that the user saw.</summary>
public static partial class RecycleRefusal
{
    // Observations may replace either side without clearing last_error. The failure belongs to the refused version.
    internal static string Note(PairDef pair, ItemRow row, string content) => nameof(TextKey.RecycleUnavailable) + "\t" +
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { pair.Id, pair.Roots, row.Key,
            row.LocalName, row.Local, row.RemoteName, row.Remote, row.Base, content }))) + "." + content;

    /// <summary>Returns the refused content hash only while the stored confirmation still matches this row.</summary>
    public static string? BoundHash(PairDef pair, ItemRow? row, string? version)
    {
        if (row?.Local is not { IsFolder: false, Size: >= 0 } || pair.LastError != null || version == null ||
            row.LastError != nameof(TextKey.RecycleUnavailable) + "\t" + version) return null;
        if (new PathScope(pair,new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType).Excludes(row.Path,row.Path,false)) return null;
        var separator = version.IndexOf('.');
        if (separator < 0) return null;
        var content = version[(separator + 1)..];
        return row.LastError == Note(pair, row, content) ? content : null;
    }
}
