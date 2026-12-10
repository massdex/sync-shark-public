using System.ComponentModel;
namespace SyncShark.Core.LocalFeed;

public static class LocalStat
{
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
