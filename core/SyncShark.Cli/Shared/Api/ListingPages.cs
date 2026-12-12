using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Joins the pages a paged folder listing sends as outputs to its final rows, for a caller that takes no progress.</summary>
internal sealed class ListingPages
{
    private List<FolderChild>? rows;

    internal static ListingPages? For<T>(T input, bool progress) => !progress && input is FolderChildren { Paged: true } ? new() : null;

    /// <summary>False when the output is not a nonempty page, so the call's outcome is unknown.</summary>
    internal bool Add(ReadOnlySpan<byte> json)
    {
        if (JsonSerializer.Deserialize<FolderChild[]>(json, ApiExchange.Reply) is not { Length: > 0 } page) return false;
        (rows ??= []).AddRange(page); return true;
    }

    /// <summary>The whole listing, or null when the final rows are unreadable.</summary>
    internal ApiResult? Join(ApiResult result)
    {
        if (rows == null) return result;
        if (!result.IsOk() && result.Value is not JsonElement { ValueKind: JsonValueKind.Array }) return result with { Value = rows.ToArray() };
        if (result.Value is not JsonElement last || last.Deserialize<FolderChild[]>(ApiExchange.Reply) is not { } tail) return null;
        rows.AddRange(tail); return result with { Value = rows.ToArray() };
    }
}
