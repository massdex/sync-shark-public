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
            Check.Require(cli::SyncShark.Cli.Shared.CliSyntax.Parse(["pairs", verb, "--pair", "p", "--side", "local"], out var error) == null &&
                error == $"pairs {verb} requires --rel <path>.", verb);
        var help = cli::SyncShark.Cli.Shared.CliSyntax.Help().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var row in rows) Check.Require(help.Contains(row.Usage, StringComparer.Ordinal), row.Usage);
    }
}
