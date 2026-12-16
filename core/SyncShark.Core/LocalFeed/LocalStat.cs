using System.ComponentModel;
namespace SyncShark.Core.LocalFeed;

public static class LocalStat
{
    internal static void CheckAlternate(string component)
    {
        if (component.Length > LocalWalk.MaxNameCharacters || !PathNames.IsWindowsTransferPath(component))
            throw new ItemFailedException(component, TextKey.FailNameForbidden, null);
    }

    /// <summary>Read a logical name in one call on a hit, retaining the selected relative path for an arrival walk.</summary>
    public static LocalSeen Read(PairDef pair, string path) => ReadComposed(pair, PathNames.Composed(path));
    internal static LocalSeen ReadComposed(PairDef pair, string path)
    {
        var facts = Read(Path.Combine(pair.LocalRoot, path));
        if (facts != null || PathNames.Alternate(path, _ => { }) is null) return new(path, facts);
        return PathNames.Resolve(pair.LocalRoot, path, Read, CheckAlternate) ?? throw new IOException(Text.Get(TextKey.FailChanged, (TextArg.Path, path)));
    }

    public static LocalFacts? Read(string fullPath) => Read(fullPath,out _,false);
    internal static LocalFacts? Read(string fullPath,out bool needsMark,bool nominate)
    {
        needsMark=false;
        try
        {
            Placeholders.Expose();
            using var handle = LocalNative.Open(fullPath,LocalNative.ReadAttributes,FileShare.ReadWrite | FileShare.Delete);
            var facts=LocalNative.Facts(handle,LocalNative.Info(handle),out needsMark,nominate);
            return facts;
        }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return null; }
        catch (Win32Exception e) { throw LocalNative.Native(e.NativeErrorCode); }
    }
}
