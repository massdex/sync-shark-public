using System.ComponentModel;
namespace SyncShark.Core.LocalFeed;

public static class LocalStat
{
    public static LocalFacts? Read(string fullPath)
    {
        try
        {
            Placeholders.Expose();
            using var handle = LocalNative.Open(fullPath,LocalNative.ReadAttributes,FileShare.ReadWrite | FileShare.Delete);
            return LocalNative.Facts(handle);
        }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return null; }
        catch (Win32Exception e) { throw LocalNative.Native(e.NativeErrorCode); }
    }
}
