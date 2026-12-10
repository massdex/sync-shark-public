namespace SyncShark.Core.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--drive-kernel"]) return await Host.DriveKernelChecks.Run();
        if (args is ["--drive-kernel-client",var mode,var path,var key]) return Host.DriveKernelChecks.Client(mode,path,key);
        if (args is ["--literal-sites", var candidate, var release, var output, _, ..]) { Layout.LiteralsChecks.WriteLiteralSites(candidate, release, output, args[4..]); return 0; }
        var options = CheckArguments.Parse(args); var failed = false;
        try {
            var checks = CheckRegistry.All(options);
            if (options.CheckName != null) checks = [checks.Single(c => c.Name == options.CheckName)];
            foreach (var check in checks) {
                try { await check.Run(); Console.WriteLine($"PASS {check.Name}"); }
                catch (NotImplementedException) { Console.WriteLine($"NOT IMPLEMENTED {check.Name}"); failed |= options.Strict; }
                catch (Exception error) { Console.Error.WriteLine($"FAIL {check.Name}: {error}"); failed = true; }
            }
        } finally { Convergence.RecycleBinReader.CleanInvocation(); }
        return failed ? 1 : 0;
    }
}
