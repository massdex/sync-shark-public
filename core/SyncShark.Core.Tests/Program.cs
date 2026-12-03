namespace SyncShark.Core.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--literal-sites", var root, var release, var output]) { Layout.LiteralsChecks.WriteLiteralSites(root, release, output); return 0; }
        if (args is ["--packaged-long-path"]) { await Act.ActorChecks.PackagedLongPath(); return 0; }
        var options = CheckArguments.Parse(args); var failed = false;
        try {
            foreach (var check in CheckRegistry.All(options)) {
                try { await check.Run(); Console.WriteLine($"PASS {check.Name}"); }
                catch (NotImplementedException) { Console.WriteLine($"NOT IMPLEMENTED {check.Name}"); failed |= options.Strict; }
                catch (Exception error) { Console.Error.WriteLine($"FAIL {check.Name}: {error}"); failed = true; }
            }
        } finally { Convergence.RecycleBinReader.CleanInvocation(); }
        return failed ? 1 : 0;
    }
}
