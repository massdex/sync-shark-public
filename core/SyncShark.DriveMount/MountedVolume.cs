#if WINDOWS
using Fsp;
using System.Security.Cryptography;
using System.Text;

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
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)));
        driver=new(volume) { Prefix=@"\SyncShark\"+key, FileSystemName="SyncShark", CasePreservedNames=true,
            UnicodeOnDisk=true, PostCleanupWhenModifiedOnly=false, FlushAndPurgeOnCleanup=true };
        try { int status=driver.Preflight(mount); if(status>=0) status=driver.Mount(mount); if(status<0) throw new IOException(Text.Get(TextKey.DriveMountFailed,(TextArg.Path,mount),(TextArg.Value,status.ToString("X8",System.Globalization.CultureInfo.InvariantCulture)))); }
        catch { driver.Dispose(); throw; }
    }
    public void Dispose() { volume.Stop(); try { driver.Dispose(); } finally { volume.ReleaseClean(); } }
}
#endif
