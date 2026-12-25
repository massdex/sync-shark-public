namespace SyncShark.Core.Tests;

/// <summary>What the check runner answers for a check that the device could not run.</summary>
internal static class RunnerChecks
{
    public static async Task Run()
    {
        var output = Console.Out;
        using var lines = new StringWriter();
        bool whole, named, passed;
        Console.SetOut(lines); // A caller counts the runner's own lines.
        try
        {
            Check[] missing = [new("sample", () => { Check.Missing = "nothing here"; return Task.CompletedTask; })];
            whole = await Program.Run(missing, named: false);
            named = await Program.Run(missing, named: true);
            passed = !await Program.Run([new("sample", () => Task.CompletedTask)], named: true);
        }
        finally { Console.SetOut(output); Check.Missing = null; }
        Check.Require(named, "A check asked for by name that could not run ended as a success");
        Check.Require(!whole && passed && lines.ToString().Split(Environment.NewLine) is ["NOT RUN sample: nothing here", "NOT RUN sample: nothing here", "PASS sample", ""],
            "The runner failed a whole run for a check the device cannot run, or reported it otherwise: " + lines);
    }
}
