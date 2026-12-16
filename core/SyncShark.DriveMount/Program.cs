using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount;

internal static class Program
{
    private const int Success=0, Failed=1;
    internal static async Task<int> Main(string[] args) {
        using var app = LogFiles.OpenApp(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        try {
            switch(args) {
                case [InstallerNames.DriveProbe]: return WinFspRuntime.Ready()?Success:Failed;
                case [InstallerNames.DriveInstall]: var sent = await WinFspInstaller.Install(default); LogFiles.Result(InstallerNames.DriveInstall,sent ? LogLine.Requested : ApiResult.Failed); return sent?Success:Failed;
                case [InstallerNames.MountVerb,var instance,var account,[var letter],var title,var directory]:
                    var pref=new DrivePreference(letter,title).Validate();
                    await new DriveClient(new(instance,ApiWire.Version,Environment.ProcessId,account,pref.Letter,directory)).Mount(pref);return Success;
                default:return Failed;
            }
        } catch(Exception e) when(e is not OutOfMemoryException) {LogFiles.Result(nameof(DriveClient),e.GetType().Name);Console.Error.WriteLine(e.GetBaseException().Message);return Failed;}
    }
}
