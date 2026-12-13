using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

public static partial class RecycleRefusal
{
    /// <summary>Checks the current refusal, then verifies and removes the PC file through the same held handle.</summary>
    public static async Task Delete(PairDef pair, ItemRow row, string version, IContentHash hash, Func<Action<PairDef, ItemRow>, Task> confirm, CancellationToken ct)
    {
        if (BoundHash(pair,row,version) is not {} content)
            throw new InvalidDataException(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, row.Path)));
        using var target = new LocalWrites.Target(pair, row.Path);
        using var file = NativeWrites.Open(target.Full, LocalNative.ReadData | LocalNative.DeleteAccess, FileShare.Read);
        var facts = LocalNative.Facts(file);
        using var source = new FileStream(file, FileAccess.Read);
        if (facts.Size < 0 || facts != row.Local ||
            await ContentDigest.Digest(source, hash, null, ct) != content)
            throw new InvalidDataException(Text.Get(TextKey.FailChanged, (TextArg.Path, row.Path)));
        await confirm((current, item) => {
            ct.ThrowIfCancellationRequested();
            if (BoundHash(current,item,version) != content || LocalNative.Facts(file) != item.Local)
                throw new InvalidDataException(Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, row.Path)));
            NativeWrites.Discard(file, ignoreReadOnly: true);
            source.Dispose(); // Complete delete-on-close before waking the loop.
        });
    }
}
