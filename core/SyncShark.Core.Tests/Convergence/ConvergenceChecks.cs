using SyncShark.Cases.Tests.Convergence;

namespace SyncShark.Core.Tests.Convergence;

internal static class ConvergenceChecks
{
    private static IDeviceFixture Pc(FakeTimeProvider clock) => new PcUser(clock);
    public static async Task Run(CheckArguments options) {
        int seed=options.Seed??0;
        int ran=0;
        List<string> notCovered=[], failures=[];
        async Task RunRow(CaseRow row) {
            try {
                if (await new World(row.World,seed,Pc).RunAsync(row,CancellationToken.None)) ran++; else notCovered.Add(row.Id);
            } catch (Exception error) { failures.Add($"{row.Id}: {error}"); }
        }
        foreach (var cap in new[] {2, 3, 4}) foreach (var row in SyncShark.Cases.Tests.Convergence.Cases.FolderOperations())
            await RunRow(row with {TurnSize = cap});
        foreach(var row in SyncShark.Cases.Tests.Convergence.Cases.Rows.Concat(CasesB.Rows)) await RunRow(row);
        var totals=$"run={ran}, not-covered={notCovered.Count}, failed={failures.Count}";
        Console.WriteLine(totals);
        foreach(var id in notCovered) Console.WriteLine($"NOT COVERED {id}: this device lacks what the case needs");
        if (notCovered.Count != 0) Check.Missing = $"cases not covered: {string.Join(", ", notCovered)}; {Check.Missing ?? "this device lacks what they need"}";
        Check.Require(ran != 0 && failures.Count == 0, string.Join(Environment.NewLine, failures.Prepend(totals)));
    }
}
