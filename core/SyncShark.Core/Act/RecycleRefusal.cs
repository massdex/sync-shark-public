using System.Security.Cryptography;
using System.Text.Json;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>Binds an explicit permanent delete to the recycle refusal that the user saw.</summary>
public static class RecycleRefusal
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
        var separator = version.IndexOf('.');
        if (separator < 0) return null;
        var content = version[(separator + 1)..];
        return row.LastError == Note(pair, row, content) ? content : null;
    }

    /// <summary>Checks the current refusal, then verifies and removes the PC file through the same held handle.</summary>
    public static async Task Delete(PairDef pair, ItemRow row, string version, IContentHash hash, CancellationToken ct)
    {
        if (BoundHash(pair, row, version) is not {} content ||
            new PathScope(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType).Excludes(row.Path, row.Path, false))
            throw new InvalidDataException(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, row.Path)));
        using var target = new LocalWrites.Target(pair, row.Path);
        using var file = NativeWrites.Open(target.Full, LocalNative.ReadData | LocalNative.DeleteAccess, FileShare.Read);
        var info = LocalNative.Info(file);
        using var source = new FileStream(file, FileAccess.Read);
        if (LocalWrites.Facts(info) != row.Local || LocalNative.Classify(file, info.Attributes) != null ||
            await LocalWrites.Digest(source, hash, null, ct) != content)
            throw new InvalidDataException(Text.Get(TextKey.FailChanged, (TextArg.Path, row.Path)));
        ct.ThrowIfCancellationRequested();
        NativeWrites.Discard(file);
    }
}
