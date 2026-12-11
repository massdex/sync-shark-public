namespace SyncShark.Core.Contracts;

/// <summary>A pending first sync limited to Path ("" = whole pair) with the choices of the action that started it.
/// Scanned: its range Repair has completed once; afterwards only its own failing rows retry, never another scan (cost gate 1.13).</summary>
public sealed record FirstSyncRange(string Path, FirstRunPolicy Differs, OneSidePolicy OneSide,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Scanned = false)
{
    /// <summary>The same pending action, scanned or not.</summary>
    public bool SameAction(FirstSyncRange other) => this with { Scanned = false } == other with { Scanned = false };

    /// <summary>Why a first sync cannot use these two choices, or null when it can: Match exactly needs a side that wins.</summary>
    public static string? Refusal(FirstRunPolicy differs, OneSidePolicy oneSide) =>
        differs == FirstRunPolicy.NewestWins && oneSide == OneSidePolicy.MatchExactly ? Text.Get(TextKey.MatchNeedsWinner) : null;
}
