using System.Text.Json;
using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Notice outcomes, the first non-success word and the exclusive key for the next batch, if any.</summary>
public sealed record NoticeActionResult(IReadOnlyDictionary<string, long> Counts, string? FirstNotDone,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next = null)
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
