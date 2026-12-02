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
            var info = LocalNative.Info(handle);
            return new(info.Folder, unchecked((long)info.Identity.FileId), LocalNative.Classify(handle,info.Attributes) is not null ? -1 : info.Folder ? 0 : info.Size, info.Folder ? 0 : info.Modified.UtcTicks, info.Attributes);
        }
        catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return null; }
        catch (Win32Exception e) { throw LocalNative.Native(e.NativeErrorCode); }
    }
}
