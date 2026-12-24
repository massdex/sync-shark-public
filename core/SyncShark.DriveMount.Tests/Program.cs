namespace SyncShark.DriveMount.Tests;
internal static class Program
{
    internal static async Task<int> Main(string[] args) {
        if(args is ["--drive-kernel-client",var mode,var path,var key]) return DriveKernelChecks.Client(mode,path,key);
        using var stop=new CancellationTokenSource();
        void Interrupt(object? _,ConsoleCancelEventArgs e) {
            e.Cancel=true;
            stop.Cancel();
        }
        Console.CancelKeyPress+=Interrupt;
        try {
            if(args is ["--drive-kernel"]) return await DriveKernelChecks.Run(stop.Token);
            await InstallerStageChecks.Run(args switch {
                ["--installer-signed-fixture",var fixture]=>fixture,
                ["--installer-signed-fixture",..]=>throw new ArgumentException("Expected a local MSI path."),
                _=>null
            });
            await DriveChecks.Run();
            await AdmissionChecks.Run(stop.Token); // Last: it needs the host's address, which an installed app on this machine holds.
        } finally { Console.CancelKeyPress-=Interrupt; }
        return 0;
    }
}
internal static class Check
{
    internal static void Require(bool matches,string reason) { if(!matches) throw new InvalidDataException(reason); }
}
