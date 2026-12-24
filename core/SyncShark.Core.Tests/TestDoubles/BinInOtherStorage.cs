namespace SyncShark.Core.Tests.TestDoubles;

/// <summary>Local files whose bin lies in another storage, as on a phone: a folder goes item by item, each file as it is read at its turn.
/// <paramref name="taking"/> is what the user does while a file is copied.</summary>
internal sealed class BinInOtherStorage(ILocalFiles files, Action<string>? taking = null) : PortableNames(files), ILocalFiles
{
    bool ILocalFiles.TakesFoldersApart => true;
    public override string LocalPath(string path) => PathNames.NormalizeRelative(path);
    async Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
    {
        if (!expected.IsFolder) taking?.Invoke(path);
        else foreach (var entry in Directory.GetFileSystemEntries(Path.Combine(pair.LocalRoot, path)))
        {
            var child = PathNames.Child(path, Path.GetFileName(entry));
            await ((ILocalFiles)this).Recycle(pair, child, Read(pair, child)!, ct);
        }
        return await Recycle(pair, path, expected, ct, newHash);
    }
}
