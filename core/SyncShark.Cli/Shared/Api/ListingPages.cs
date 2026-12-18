using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Joins the pages a paged folder listing sends as outputs to its final rows, for a caller that takes no progress.</summary>
internal sealed class ListingPages(bool cursorTerminal)
{
    private List<FolderChild[]>? pages;
    private bool needsReceiver;

    internal static ListingPages? For<T>(T input, bool progress) => progress ? null : input switch {
        FolderChildren { Account: not null } or ICursorListingRequest => new(true),
        FolderChildren { Paged: true } => new(false), _ => null };

    /// <summary>False when the output is not a nonempty page, so the call's outcome is unknown.</summary>
    internal bool Add(ReadOnlySpan<byte> json)
    {
        if (JsonSerializer.Deserialize<FolderChild[]>(json, ApiExchange.Reply) is not { Length: > 0 } page) return false;
        // Cursor listings have two distinct outputs: rows and a terminal cursor. Never replace either with the other.
        if (cursorTerminal) needsReceiver = true;
        else (pages ??= []).Add(page);
        return true;
    }

    /// <summary>The whole listing, or null when the final rows are unreadable.</summary>
    internal ApiResult? Join(ApiResult result)
    {
        if (cursorTerminal) return needsReceiver && result.IsOk() ? result with { Status = ApiResult.Unrepresentable } : result;
        if (pages == null) return result;
        if (result.IsOk() || result.Value is JsonElement { ValueKind: JsonValueKind.Array }) {
            if (result.Value is not JsonElement last || last.Deserialize<FolderChild[]>(ApiExchange.Reply) is not { } tail) return null;
            if (tail.Length != 0) pages.Add(tail);
        }
        if (pages.Count == 1) return result with { Value = pages[0] };
        var rows = new FolderChild[pages.Sum(page => page.Length)];
        int offset = 0;
        foreach (var page in pages) {
            page.CopyTo(rows, offset);
            offset += page.Length;
        }
        return result with { Value = rows };
    }
}
