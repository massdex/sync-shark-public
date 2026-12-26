using System.Text.Json;

namespace SyncShark.Core.Contracts;

/// <summary>Reads the operations of the embedded command catalog.</summary>
public static class CliCatalogResource
{
    /// <summary>Maps operation keys and CLI aliases to the method name owned by the embedded catalog.</summary>
    public static Dictionary<string,string> Methods(JsonElement root)
    {
        static string Word(JsonElement value) => value.GetString() ?? throw new InvalidDataException(ResourceNames.Cli);
        return root.GetProperty("operations").EnumerateArray().SelectMany(row =>
            row.GetProperty("cli").EnumerateArray().Select(Word).Append(Word(row.GetProperty("key")))
                .Distinct().Select(key => (key, method:Word(row.GetProperty("method")))))
            .ToDictionary(pair => pair.key, pair => pair.method);
    }

    /// <summary>Whether a catalog operation kind changes state: act does, read and watch do not; an unknown kind is refused.</summary>
    public static bool ChangesState(string? kind) => kind switch {
        "act" => true,
        "watch" or "read" => false,
        _ => throw new InvalidDataException(kind ?? ResourceNames.Cli)
    };

    /// <summary>The method names the catalog marks as state changes (kind act); a read never changes state.</summary>
    public static HashSet<string> ChangingMethods(JsonElement root) =>
        root.GetProperty("operations").EnumerateArray()
            .Where(row => ChangesState(row.GetProperty("kind").GetString()))
            .Select(row => row.GetProperty("method").GetString() ?? throw new InvalidDataException(ResourceNames.Cli))
            .ToHashSet(StringComparer.Ordinal);
}
