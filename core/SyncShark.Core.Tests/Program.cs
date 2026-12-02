namespace SyncShark.Core.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--literal-sites", var root, var release, var output]) { Layout.LiteralsChecks.WriteLiteralSites(root, release, output); return 0; }
        if (args is ["--packaged-long-path"]) { await Act.ActorChecks.PackagedLongPath(); return 0; }
        var options = CheckArguments.Parse(args); var failed = false;
        using var globalGuard = new System.Threading.Timer(_ =>
        {
            Console.Error.WriteLine($"GLOBAL-TIMEOUT current={SyncShark.Core.Diag.CurrentCase}");
            Environment.Exit(3);
        }, null, TimeSpan.FromMinutes(20), Timeout.InfiniteTimeSpan);
        if (options.ConvergenceRepeat > 0)
        {
            int convFails = 0;
            for (int i = 0; i < options.ConvergenceRepeat; i++)
            {
                try { await SyncShark.Core.Tests.Convergence.ConvergenceChecks.Run(options); Console.WriteLine($"CONV-OK round {i}"); }
                catch (Exception error) { convFails++; Console.Error.WriteLine($"CONV-FAIL round {i}: {error.GetType().Name}: {error.Message}"); }
            }
            Console.WriteLine($"DIAG-CONV repeat={options.ConvergenceRepeat} fails={convFails}");
            return convFails == 0 ? 0 : 1;
        }
        if (options.Case != null)
        {
            var rows = SyncShark.Core.Tests.Convergence.Cases.FolderOperations().Concat(SyncShark.Core.Tests.Convergence.Cases.Rows).ToArray();
            var row = rows.FirstOrDefault(r => r.Id == options.Case);
            if (row == null) { Console.Error.WriteLine("DIAG unknown case " + options.Case); return 2; }
            int fails = 0;
            for (int i = 0; i < options.Repeat; i++)
            {
                var use = options.CaseCap is int cap ? row with { TurnSize = cap } : row;
                try { await new SyncShark.Core.Tests.Convergence.World(use.World, options.Seed ?? 0).RunAsync(use, CancellationToken.None); Console.WriteLine($"OK iter {i}"); }
                catch (Exception error) { fails++; Console.Error.WriteLine($"ITER-FAIL case={options.Case} cap={options.CaseCap} iter={i}: {error.GetType().Name}: {error.Message}"); }
            }
            Console.WriteLine($"DIAG-RESULT case={options.Case} cap={options.CaseCap} repeat={options.Repeat} fails={fails}");
            return fails == 0 ? 0 : 1;
        }
        foreach (var check in CheckRegistry.All(options)) {
            try { await check.Run(); Console.WriteLine($"PASS {check.Name}"); }
            catch (NotImplementedException) { Console.WriteLine($"NOT IMPLEMENTED {check.Name}"); failed |= options.Strict; }
            catch (Exception error) { Console.Error.WriteLine($"FAIL {check.Name}: {error}"); failed = true; }
        }
        return failed ? 1 : 0;
    }
}
