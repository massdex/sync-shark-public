#if WINDOWS
using System.Diagnostics;
using SyncShark.Core.Act;
using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared;

/// <summary>Start only the verified installed mount process. No shell or inherited credentials in launch arguments.</summary>
internal static class DriveProgram
{
    internal static Process Start(params string[] args) {
        var dir=Path.Combine(AppContext.BaseDirectory,InstallerNames.DriveFolder);
        using var ancestors=new SelectedFiles.DirectoryChain(dir);
        var path=Path.Combine(dir,InstallerNames.DriveExecutable); using var held=SelectedFiles.OpenFile(path);
        if(!PeerIdentity.SignedProduct(path)) throw new UnauthorizedAccessException();
        var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=dir,CreateNoWindow=true,RedirectStandardError=args is [InstallerNames.DriveInstall]};
        foreach(var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException(Text.Get(TextKey.WinFspStart));
    }
    internal static async Task<bool> RuntimeReady(Func<string,Task<int>> run) => await run(InstallerNames.DriveProbe)==0;
    internal static async Task<int> Run(string verb) {
        using var child=Start(verb);
        var reason=child.StartInfo.RedirectStandardError ? (await child.StandardError.ReadToEndAsync()).Trim() : null;
        await child.WaitForExitAsync();
        if(child.ExitCode!=0 && !string.IsNullOrEmpty(reason)) throw new IOException(reason);
        return child.ExitCode;
    }
}
#endif
