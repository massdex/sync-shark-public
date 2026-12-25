extern alias cli;
using Approval = cli::SyncShark.Cli.Shared.AdministratorApproval;

namespace SyncShark.Core.Tests.Host;

/// <summary>setup approve asks the installed setup module, here a stand-in that never asks Windows, and fails while something is still missing.</summary>
internal static class SetupApproveCheck
{
    public static async Task Run()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var (answer, exit, said) in new[] { ("$false", 0, ""), ("$true", 1, Text.Get(TextKey.RequestFailed) + Environment.NewLine) })
            {
                File.WriteAllText(Path.Combine(folder.FullName, Approval.Module),
                    $"function {Approval.Function}([switch]$Request) {{ Set-Content \"$PSScriptRoot/asked\" $Request; {answer} }}");
                using var error = new StringWriter();
                var result = await cli::SyncShark.Cli.ApprovalCommand.RunAsync(new(folder.FullName), error);
                var asked = File.ReadAllText(Path.Combine(folder.FullName, "asked")).Trim();
                Check.Require(result == exit && error.ToString() == said && asked == "True", $"The module answered {answer}: exit {result}, asked {asked}, {error}");
            }
        }
        finally { folder.Delete(true); }
    }
}
