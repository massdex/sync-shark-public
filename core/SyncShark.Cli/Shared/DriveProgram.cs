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
        using var ancestors=new DirectoryChain(dir);
        var path=Path.Combine(dir,InstallerNames.DriveExecutable); using var held=SelectedFiles.OpenFile(path);
        if(!PeerIdentity.SignedProduct(path)) throw new UnauthorizedAccessException();
        var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=dir,CreateNoWindow=true,RedirectStandardError=args is [InstallerNames.DriveInstall] or [InstallerNames.MountVerb,..],RedirectStandardInput=args is [InstallerNames.DriveInstall]};
        foreach(var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException(Text.Get(TextKey.WinFspStart));
    }
    internal static async Task<bool> RuntimeReady(Func<string,CancellationToken,Task<int>> run,CancellationToken ct) => await run(InstallerNames.DriveProbe,ct)==0;
    /// <summary>Runs one helper command to its end; a cancel ends the probe and asks the installer helper to stop.</summary>
    internal static async Task<int> Run(string verb,CancellationToken ct) {
        using var child=Start(verb);
        if(child.StartInfo.RedirectStandardInput) return await Finish(child,ct);
        try {
            await child.WaitForExitAsync(ct);
            return child.ExitCode;
        } finally { if(!child.HasExited) child.Kill(); }
    }
    // The installer helper holds the checked package until Windows Installer ends, so it is asked to stop by closing its input and never killed.
    internal static async Task<int> Finish(Process child,CancellationToken ct) {
        using var stop=ct.Register(child.StandardInput.Close);
        var reason=(await child.StandardError.ReadToEndAsync(CancellationToken.None)).Trim();
        await child.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if(child.ExitCode!=0 && reason.Length!=0) throw new IOException(reason);
        return child.ExitCode;
    }
}
#endif
