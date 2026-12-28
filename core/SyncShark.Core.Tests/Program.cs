namespace SyncShark.Core.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--literal-sites", var candidate, var release, var output, _, ..]) { Layout.LiteralSites.Write(candidate, release, output, args[4..]); return 0; }
        var options = CheckArguments.Parse(args); var failed = false;
        try {
            foreach (var check in options.Select(CheckRegistry.All(options))) {
                Check.Missing = null;
                try { await check.Run(); Console.WriteLine(Check.Missing is {} missing ? $"NOT RUN {check.Name}: {missing}" : $"PASS {check.Name}"); }
                catch (Exception error) { Console.Error.WriteLine($"FAIL {check.Name}: {error}"); failed = true; }
                failed |= options.CheckName != null && Check.Missing != null; // A check asked for by name has to run; the caller of a whole run or a part reads its lines.
            }
        } finally {
            try { Convergence.RecycleBinReader.CleanInvocation(); }
            catch (Exception error) { Console.Error.WriteLine($"FAIL fixture cleanup: {error}"); failed = true; }
        }
        return failed ? 1 : 0;
    }
}
