using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>One item's place on the PC: the bound root and each non-link parent are held without delete sharing until its operation finishes.</summary>
internal sealed class HeldTarget : IDisposable
{
    private readonly HeldFolders parents = new();
    internal string Full { get; private set; }
    internal SafeFileHandle Parent => parents.Last;
    internal HeldTarget(PairDef pair, string path, bool createParents = false, List<HeldInfo>? ancestry = null)
    {
        LocalWrites.CheckName(path);
        Full = pair.LocalRoot;
        var root = pair.Roots ?? throw new ItemFailedException(path, TextKey.FailRootUnbound, null);
        parents.Add(DriveIdentity.Open(pair.LocalRoot, expectedRoot: LocalWalk.Expected(root)));
        try
        {
            var parts = path.Split('/');
            foreach (var component in parts.AsSpan()[..^1])
            {
                Full = Path.Combine(Full, component);
                if (createParents && Lookup(LocalStat.Read) == null) LocalWrites.CreateDirectory(Full);
                const uint access = LocalNative.Traverse | LocalNative.ReadAttributes;
                var handle = createParents ? LocalNative.Open(Full, access, FileShare.ReadWrite) : Open(access, FileShare.ReadWrite);
                parents.Add(handle);
                var info = LocalNative.Info(handle);
                if (!info.Folder || LocalNative.Facts(handle, info).Size < 0) throw new ChangedUnderneathException(Full);
                ancestry?.Add(info);
            }
            Full = Path.Combine(Full, parts[^1]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    // After a definite miss, a read or open may try the other Unicode spelling once; mutations are never retried.
    internal T Lookup<T>(Func<string, T> read)
    {
        var original = Full;
        IOException? missing = null;
        try { if (read(original) is { } result) return result; }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { missing = e; }
        var name = PathNames.Alternate(Path.GetFileName(original), LocalStat.CheckAlternate);
        if (name == null && missing != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(missing);
        if (name == null) return default!;
        Full = Path.Combine(Path.GetDirectoryName(original)!, name);
        var alternate = read(Full);
        if (alternate is null) Full = original;
        return alternate;
    }
    internal SafeFileHandle Open(uint access, FileShare share) => Lookup(full => NativeWrites.Open(full, access, share));
    public void Dispose() => parents.Dispose();
}
