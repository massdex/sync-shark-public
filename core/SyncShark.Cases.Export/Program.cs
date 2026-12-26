using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using SyncShark.Cases.Tests.Convergence;

namespace SyncShark.Cases.Export;

/// <summary>
/// Writes the shared case data and engine input→output vectors as versioned JSON for other platforms.
/// One command: `dotnet run --project core/SyncShark.Cases.Export` (add -c Release for a faster run).
/// </summary>
internal static class Program
{
    // The family templates ship no seeds; these deterministic seeds exercise every random family.
    private static readonly int[] Seeds = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    public static int Main()
    {
        try
        {
            var directory = Path.Combine(ProjectDirectory(), "export");
            var cases = new JsonArray();
            foreach (var row in Tests.Convergence.Cases.Rows.Concat(CasesB.Rows).Concat(Tests.Convergence.Cases.FolderOperations()))
            {
                if (row.Random is not { } run) { cases.Add(CaseExport.Row(row, null, null, null)); continue; }
                var seeds = run.Seeds.Count > 0 ? run.Seeds : Seeds;
                foreach (var seed in seeds)
                    cases.Add(CaseExport.Row(CaseGenerator.Generate(row, run.Family, seed), run.Family.ToString(), seed, row.Id));
            }
            var vectors = new JsonObject
            {
                ["schema_version"] = JsonValue.Create(1),
                ["path_names"] = PathVectors.Names(),
                ["ignore_rules"] = PathVectors.Ignores(),
                ["path_scopes"] = PathVectors.Scopes(),
                ["decision"] = DecideVectors.Build(),
                ["folder_state"] = FolderVectors.Build(),
                ["parsers"] = ParserVectors.Build(),
            };
            // Generate and serialize both before deleting the previous pair: a generation or serialization failure leaves it intact.
            var casesText = Serialize(new JsonObject { ["schema_version"] = JsonValue.Create(1), ["cases"] = cases });
            var vectorsText = Serialize(vectors);
            if (Directory.Exists(directory))
                foreach (var stale in new[] { "cases.json", "vectors.json" })
                    File.Delete(Path.Combine(directory, stale));
            Directory.CreateDirectory(directory);
            var casesFile = Write(directory, "cases.json", casesText);
            var vectorsFile = Write(directory, "vectors.json", vectorsText);

            var caseCount = cases.Count;
            Console.WriteLine($"cases={caseCount} rows, vectors written to {directory}");
            foreach (var file in new[] { casesFile, vectorsFile })
                Console.WriteLine($"{Path.GetFileName(file)} {new FileInfo(file).Length} bytes");
            return 0;
        }
        catch (Exception error)
        {
            // Name the exact failure; generation or serialization failures leave the previous complete pair intact.
            Console.Error.WriteLine($"EXPORT FAILED: {error.Message}");
            return 1;
        }
    }

    private static string Write(string directory, string name, string text)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Serialize(JsonNode root) =>
        root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;

    // Output goes to the project's export/ beside this file.
    private static string ProjectDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
