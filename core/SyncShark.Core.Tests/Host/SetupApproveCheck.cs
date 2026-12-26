extern alias cli;
using cli::SyncShark.Cli.Shared;
using Approval = cli::SyncShark.Cli.Shared.AdministratorApproval;
using Client = cli::SyncShark.Cli.Cli;

namespace SyncShark.Core.Tests.Host;

/// <summary>The command setup approve asks the setup module beside the program, here a stand-in that never asks Windows, and fails while something is
/// still missing.</summary>
internal static class SetupApproveCheck
{
    public static async Task Run()
    {
        // The command takes the module from the folder of the running program: here that of these tests, where setup installs nothing.
        var folder = new DirectoryInfo(Path.Combine(AppContext.BaseDirectory, "tools"));
        Check.Require(!folder.Exists, "Something else is in the place of the stand-in: " + folder.FullName);
        folder.Create();
        try
        {
            // Stopped from the start: the command asks no host, and one that did would end here before it reached the host of this user.
            using var stopped = new CancellationTokenSource(); stopped.Cancel();
            foreach (var (answer, exit, said) in new[] { ("$false", 0, ""), ("$true", 1, Text.Get(TextKey.RequestFailed) + Environment.NewLine) })
            {
                File.WriteAllText(Path.Combine(folder.FullName, Approval.Module),
                    $"function {Approval.Function}([switch]$Request) {{ Set-Content \"$PSScriptRoot/asked\" $Request; {answer} }}");
                using var error = new StringWriter();
                var result = await Client.RunAsync(["setup", "approve"], new LogFiles(), TextWriter.Null, error, stopped.Token);
                var asked = File.ReadAllText(Path.Combine(folder.FullName, "asked")).Trim();
                Check.Require(result == exit && error.ToString() == said && asked == "True", $"The module answered {answer}: exit {result}, asked {asked}, {error}");
            }
        }
        finally { folder.Delete(true); }
    }
}
