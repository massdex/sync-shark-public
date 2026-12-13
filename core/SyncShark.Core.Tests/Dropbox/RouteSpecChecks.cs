using System.Diagnostics;
using System.Text.Json.Nodes;

namespace SyncShark.Core.Tests.Dropbox;

internal static class RouteSpecChecks
{
    public static async Task Run()
    {
        var root = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root;
        var output = Path.Combine(Path.GetTempPath(), "syncshark-routes-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var start = new ProcessStartInfo("pwsh") { UseShellExecute = false };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, "tools", "Update-DropboxRoutes.ps1"),
                         "-SpecCommit", "fixture", "-SpecDir", Path.Combine(root, "core", "SyncShark.Core.Tests", "Dropbox", "RouteSpec"), "-OutputPath", output })
                start.ArgumentList.Add(argument);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            using var process = Process.Start(start)!;
            try { await process.WaitForExitAsync(stop.Token); }
            finally { if (!process.HasExited) process.Kill(); }
            Check.Require(process.ExitCode == 0, "route generator failed offline");
            var input = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "core", "SyncShark.Dropbox", "dropbox-routes.json")))!;
            var generated = JsonNode.Parse(File.ReadAllText(output))!;
            Check.Require(input["loopback"] is not null && JsonNode.DeepEquals(input["loopback"], generated["loopback"]), "route generator dropped or changed the loopback object");
            CheckRoutes(input["routes"]!.AsArray(), generated["routes"]!.AsArray());
        }
        finally
        {
            File.Delete(output);
        }
    }

    private static void CheckRoutes(JsonArray used, JsonArray generated)
    {
        var routes = generated.ToDictionary(row => (string)row!["name"]!, row => row!);
        Check.Require(routes.Keys.ToHashSet().SetEquals(used.Select(row => (string)row!["name"]!)), "generated route membership changed");
        foreach (var (name, host, style, auth, scope, policy, special, voidArg) in new[]
        {
            ("files/delete_v2", "api", "rpc", "user", "files.content.write", "write", (string?)null, false),
            ("files/list_folder/longpoll", "notify", "rpc", "noauth", "files.metadata.read", "read", "longpoll", false),
            ("files/download", "content", "download", "user", "files.content.read", "read", null, false),
            ("files/delete_batch/check", "api", "rpc", "user", "files.content.write", "read", "async-check", false),
            ("users/get_current_account", "api", "rpc", "user", "account_info.read", "read", null, true)
        })
        {
            var row = routes[name];
            Check.Require(((string?)row["host"], (string?)row["style"], (string?)row["auth"], (string?)row["scope"],
                (string?)row["policy"], (string?)row["special"], (bool?)row["voidArg"] ?? false) == (host, style, auth, scope, policy, special, voidArg),
                "incorrect generated route: " + name);
        }
    }
}
