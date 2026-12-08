using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Reply to a confirmed notice action: how many rows ended with each outcome word, and the word of the first row not done.</summary>
public sealed record NoticeActionResult(IReadOnlyDictionary<string, long> Counts, string? FirstNotDone)
{
    // Each outcome word is its member name in the wire's camel case, so the word and its name cannot drift apart.
    /// <summary>Done; the row changed since the preview; the item is also on this PC.</summary>
    public static readonly string Done = JsonNamingPolicy.CamelCase.ConvertName(nameof(Done)), Changed = JsonNamingPolicy.CamelCase.ConvertName(nameof(Changed)), OnPc = JsonNamingPolicy.CamelCase.ConvertName(nameof(OnPc));
}
