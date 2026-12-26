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
                case [InstallerNames.DriveInstall]:
                    var stop = new CancellationTokenSource();
                    // The host closes this input to give up the set-up; once Windows Installer has the package, Install stays until it ends.
                    _ = Task.Run(() => {
                        Console.OpenStandardInput().ReadByte();
                        stop.Cancel();
                    });
                    var sent = await WinFspInstaller.Install(stop.Token);
                    LogFiles.Result(InstallerNames.DriveInstall,sent ? LogLine.Requested : ApiResult.Failed);
                    return sent?Success:Failed;
                case [InstallerNames.MountVerb,var instance,var account,[var letter],var title,var directory]:
                    var pref=new DrivePreference(letter,title).Validate();
                    await new DriveClient(new(instance,ApiWire.Version,Environment.ProcessId,account,pref.Letter,directory)).Mount(pref);
                    return Success;
                default:return Failed;
            }
        } catch(Exception e) when(e is not OutOfMemoryException) {
            Console.Error.WriteLine(LogFiles.Report(nameof(DriveClient),e.GetBaseException()));
            return Failed;
        }
    }
}
