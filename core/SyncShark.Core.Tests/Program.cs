namespace SyncShark.Core.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--literal-sites", var candidate, var release, var output, _, ..]) { Layout.LiteralSites.Write(candidate, release, output, args[4..]); return 0; }
        var options = CheckArguments.Parse(args); var failed = false;
        try {
            var checks = CheckRegistry.All(options);
            if (options.CheckName != null) checks = [checks.Single(c => c.Name == options.CheckName)];
            failed = await Run(checks, options.CheckName != null);
        } finally {
            try { Convergence.RecycleBinReader.CleanInvocation(); }
            catch (Exception error) { Console.Error.WriteLine($"FAIL fixture cleanup: {error}"); failed = true; }
        }
        return failed ? 1 : 0;
    }

    /// <summary>Runs the checks and answers whether one failed. A check asked for by name fails when it could not run; a whole run only reports it, and its caller reads the lines.</summary>
    internal static async Task<bool> Run(IEnumerable<Check> checks, bool named)
    {
        var failed = false;
        foreach (var check in checks) {
            Check.Missing = null;
            try { await check.Run(); Console.WriteLine(Check.Missing is {} missing ? $"NOT RUN {check.Name}: {missing}" : $"PASS {check.Name}"); }
            catch (Exception error) { Console.Error.WriteLine($"FAIL {check.Name}: {error}"); failed = true; }
            failed |= named && Check.Missing != null;
        }
        return failed;
    }
}
