using System.Diagnostics;
using System.Text.Json.Nodes;

namespace SyncShark.Core.Tests.Dropbox;

internal static class RouteSpecChecks
{
    public static Task Run() => RegeneratedLoopbackAsync(CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root);
    // Runs the generator offline on the synthetic spec in RouteSpec/ (no provider fetch) into a temporary file and
    // requires that its output carries the input catalog's loopback object unchanged. root is the checked-out source root.
    private static async Task RegeneratedLoopbackAsync(string root)
    {
        var output = Path.Combine(Path.GetTempPath(), "syncshark-routes-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, "tools", "Update-DropboxRoutes.ps1"),
                         "-SpecCommit", "fixture", "-SpecDir", Path.Combine(root, "tests", "SyncShark.Engine.Tests", "Dropbox", "RouteSpec"), "-OutputPath", output })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await stdout;
            Check.Require(process.ExitCode == 0, "route generator failed offline: " + await stderr);
            var input = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "core", "SyncShark.Dropbox", "dropbox-routes.json")))!["loopback"];
            var generated = JsonNode.Parse(File.ReadAllText(output))!["loopback"];
            Check.Require(input is not null && JsonNode.DeepEquals(input, generated), "route generator dropped or changed the loopback object");
        }
        finally
        {
            File.Delete(output);
        }
    }
}
