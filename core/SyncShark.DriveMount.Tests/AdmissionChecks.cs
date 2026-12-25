using System.Diagnostics;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount.Tests;

internal static class AdmissionChecks
{
    internal static async Task Run(CancellationToken stop) {
        var slot=new DriveAdmission("original",ApiWire.Version,Environment.ProcessId,"account",'X',AppContext.BaseDirectory);
        Check.Require(!DriveClient.Admitted(new(ApiResult.Ok,new object()),slot),"Generic success admitted a mount process");
        foreach(var other in new[]{slot with {Instance="other"},slot with {Pid=slot.Pid+1},slot with {Account="foreign"},slot with {Letter='Y'},slot with {RunDirectory=Path.GetTempPath()}})
            Check.Require(!DriveClient.Admitted(new(ApiResult.Ok,other),slot),"Mismatched assignment admitted a mount process");
        Check.Require(DriveClient.Admitted(new(ApiResult.Ok,slot),slot),"Assigned mount process rejected");
        // FirstPipeInstance refuses rather than contacting a real host if this isolated runner already has one.
        using var fake=new NamedPipeServerStream(PipeName.Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance|PipeOptions.CurrentUserOnly);
        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,InstallerNames.DriveExecutable)){UseShellExecute=false};
        foreach(var arg in new[]{InstallerNames.MountVerb,slot.Instance,slot.Account,slot.Letter.ToString(),"Test",slot.RunDirectory})start.ArgumentList.Add(arg);
        // The core checks' 30-second watchdog, linked to the caller's stop: a stuck child fails the check instead of blocking CI.
        using var watch=CancellationTokenSource.CreateLinkedTokenSource(stop);
        watch.CancelAfter(TimeSpan.FromSeconds(30));
        var connected=fake.WaitForConnectionAsync(watch.Token);
        using var child=Process.Start(start)!;
        var exit=child.WaitForExitAsync(watch.Token);
        try {
            if(await Task.WhenAny(connected,exit)!=connected) {
                await exit;
                throw new InvalidDataException("Mount process did not attempt its host bootstrap");
            }
            // The fake stays connected: a pass must be the child's own refusal, not a broken handshake.
            await connected;
            await exit;
        } catch(OperationCanceledException) when(!stop.IsCancellationRequested) { throw new InvalidDataException("Mount process did not exit."); }
        finally { try { child.Kill(true); } catch(InvalidOperationException) { } }
        Check.Require(child.ExitCode!=0,"An unsigned fake host admitted the real mount process");
    }
}
