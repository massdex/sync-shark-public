extern alias cli;
using System.Text.Json;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks every published commandâ€™s usage against both its help and its capability row.</summary>
public static class CliParityChecks
{
    public static async Task Run()
    {
        var document = await File.ReadAllLinesAsync(CoreLayoutChecks.Arguments.Inventory);
        using var stream = typeof(Text).Assembly.GetManifestResourceStream(ResourceNames.Cli) ?? throw new InvalidDataException(ResourceNames.Cli);
        using var catalog = JsonDocument.Parse(stream);
        var rows = catalog.RootElement.GetProperty("commands").EnumerateArray().Select(x =>
            (Name: x.GetProperty("command").GetString()!, Usage: x.GetProperty("usage").GetString()!)).ToArray();
        Check.Require(rows.Length > 0 && rows.Select(x => x.Name).Distinct().Count() == rows.Length, "Empty or duplicate command registry");
        foreach (var row in rows)
            Check.Require(document.Count(line => line.StartsWith($"| `{row.Name}` | `{row.Usage.Replace("|", "\\|")}` |", StringComparison.Ordinal)) == 1, row.Name);
        foreach (var verb in new[] { "restore", "exclude", "delete" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", verb, "--pair", "p"]) == null,
                $"Notice {verb} accepted an unspecified path");
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", "delete", "--pair", "p", "--rel", "x"]) == null,
            "Permanent delete accepted no refusal version");
        foreach (var verb in new[] { "retry", "ignore" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([verb, "--pair", "p", "--rel", "x"]) != null &&
                cli::SyncShark.Cli.Shared.CliSyntax.Parse(["notices", verb, "--pair", "p", "--rel", "x"]) == null, verb);
        foreach (var verb in new[] { "exclude", "include" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", verb, "--pair", "p"], out var error) == null &&
                error == $"pairs {verb} requires --rel <path>.", verb);
        foreach (var verb in new[] { "make online-only", "keep on this pc" }) {
            var words = verb.Split(' ');
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([..words, "--pair", "p", "--rel", "folder/file"]) != null &&
                cli::SyncShark.Cli.Shared.CliSyntax.Parse([..words, "--pair", "p"]) == null, verb);
        }
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "rename", "--pair", "p"]) == null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "rename", "--name", "New name"]) == null, "Rename requires both ID and name");
        foreach (var choice in new[] { "sync-shark", "dropbox" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "explorer-icon", "--pair", "p", "--choice", choice]) != null, choice);
        foreach (var choice in new[] { "cancel", "download", "now" })
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "remove", "--pair", "p", "--choice", choice]) != null, choice);
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "remove", "--pair", "p"]) != null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", "new-files", "--pair", "p"]) == null, "Remove offers choices; new-files requires one");
        string[] create = ["folders", "create", "--account", "a", "--path", "/"];
        Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse([..create,"--name","Child"]) != null &&
            cli::SyncShark.Cli.Shared.CliSyntax.Parse(create) == null && new[]{"..","a/b",@"a\b"}.All(name =>
                cli::SyncShark.Cli.Shared.CliSyntax.Parse([..create,"--name",name]) == null), "Folder creation needs one child name");
        var help = cli::SyncShark.Cli.Shared.CliSyntax.Help().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var row in rows) Check.Require(help.Contains(row.Usage, StringComparer.Ordinal), row.Usage);
    }
}
