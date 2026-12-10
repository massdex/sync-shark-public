using System.Diagnostics;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount.Tests;

internal static class AdmissionChecks
{
    internal static async Task Run() {
        var slot=new DriveAdmission("original",ApiWire.Version,Environment.ProcessId,"account",'X',AppContext.BaseDirectory);
        Check.Require(!DriveClient.Admitted(new(ApiResult.Ok,new object()),slot),"Generic success admitted a mount process");
        foreach(var other in new[]{slot with {Instance="other"},slot with {Pid=slot.Pid+1},slot with {Account="foreign"},slot with {Letter='Y'},slot with {RunDirectory=Path.GetTempPath()}})
            Check.Require(!DriveClient.Admitted(new(ApiResult.Ok,other),slot),"Mismatched assignment admitted a mount process");
        Check.Require(DriveClient.Admitted(new(ApiResult.Ok,slot),slot),"Assigned mount process rejected");
        // FirstPipeInstance refuses rather than contacting a real host if this isolated runner already has one.
        using var fake=new NamedPipeServerStream(PipeName.Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance|PipeOptions.CurrentUserOnly);
        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,InstallerNames.DriveExecutable)){UseShellExecute=false};
        foreach(var arg in new[]{InstallerNames.DriveMount,slot.Instance,slot.Account,slot.Letter.ToString(),"Test",slot.RunDirectory})start.ArgumentList.Add(arg);
        var connected=fake.WaitForConnectionAsync(); using var child=Process.Start(start)!; var exit=child.WaitForExitAsync();
        if(await Task.WhenAny(connected,exit)!=connected) throw new InvalidDataException("Mount process did not attempt its host bootstrap");
        await connected; await exit; Check.Require(child.ExitCode!=0,"An unsigned fake host admitted the real mount process");
    }
}
