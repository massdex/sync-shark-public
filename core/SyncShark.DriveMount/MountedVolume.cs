using Fsp;

namespace SyncShark.DriveMount;

internal sealed class MountedVolume : IDisposable
{
    private readonly FileSystemHost driver;
    private readonly AccountVolume volume;
    internal Task Stopped=>volume.Stopped;
    internal MountedVolume(string account,DriveOperations ops,Func<DrivePreference> preference,Action<string> label)
    {
        volume=new(ops,preference,label);
        var mount=preference().Letter+":";
        driver=new(volume) { Prefix=DrivePreference.NetworkPrefix(account), FileSystemName="SyncShark", CasePreservedNames=true,
            UnicodeOnDisk=true, PostCleanupWhenModifiedOnly=false, FlushAndPurgeOnCleanup=true };
        try {
            int status=driver.Preflight(mount);
            if(status>=0) status=driver.Mount(mount);
            if(status<0) throw new IOException(Text.Get(TextKey.DriveMountFailed,(TextArg.Path,mount),(TextArg.Value,status.ToString("X8",System.Globalization.CultureInfo.InvariantCulture))));
        }
        catch {
            driver.Dispose();
            throw;
        }
    }
    public void Dispose() {
        volume.Stop();
        try { driver.Dispose(); }
        finally { volume.ReleaseClean(); }
    }
}
