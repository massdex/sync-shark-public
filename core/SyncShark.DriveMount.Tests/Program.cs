namespace SyncShark.DriveMount.Tests;
internal static class Program
{
    internal static async Task<int> Main(string[] args) {
        if(args is ["--drive-browse"]) { DriveChecks.Browse();return 0; }
        if(args is ["--drive-kernel"]) return await DriveKernelChecks.Run();
        if(args is ["--drive-kernel-client",var mode,var path,var key]) return DriveKernelChecks.Client(mode,path,key);
        InstallerStageChecks.Run(); await AdmissionChecks.Run(); await DriveChecks.Run(); return 0;
    }
}
internal static class Check
{
    internal static void Require(bool matches,string reason) { if(!matches) throw new InvalidDataException(reason); }
}
