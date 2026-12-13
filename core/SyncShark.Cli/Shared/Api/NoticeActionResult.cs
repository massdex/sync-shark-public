using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Reply to a confirmed notice action: how many rows ended with each outcome word, and the word of the first row not done.</summary>
public sealed record NoticeActionResult(IReadOnlyDictionary<string, long> Counts, string? FirstNotDone)
{
    // Each outcome word is its member name in the wire's camel case, so the word and its name cannot drift apart.
    /// <summary>Done; the row changed since the preview; the item is also on this PC.</summary>
    public static readonly string Done = JsonNamingPolicy.CamelCase.ConvertName(nameof(Done)), Changed = JsonNamingPolicy.CamelCase.ConvertName(nameof(Changed)), OnPc = JsonNamingPolicy.CamelCase.ConvertName(nameof(OnPc));

    /// <summary>The outcome word of a rename, the same rule as the words above; Done and Changed are those words.</summary>
    public static string Word(RenameOutcome outcome) => JsonNamingPolicy.CamelCase.ConvertName(outcome.ToString());

    /// <summary>One count per outcome word and the first word that is not done.</summary>
    public static NoticeActionResult Of(IEnumerable<string> words)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        string? firstNotDone = null;
        foreach (var word in words) {
            counts[word] = counts.GetValueOrDefault(word) + 1;
            if (word != Done) firstNotDone ??= word;
        }
        return new(counts, firstNotDone);
    }
}
