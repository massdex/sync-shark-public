namespace SyncShark.Cli.Shared.Api;

/// <summary>The pause durations every client and the CLI offer, by their command words, and the resume time each one sends with the pause.</summary>
public static class PauseChoice
{
    /// <summary>Pause for half an hour.</summary>
    public const string HalfHour = "half-hour";

    /// <summary>Pause until the start of tomorrow.</summary>
    public const string Tomorrow = "tomorrow";

    /// <summary>Pause until the user resumes.</summary>
    public const string Indefinite = "indefinite";

    /// <summary>Each choice in menu order with the text key of its label.</summary>
    public static IReadOnlyList<(string Choice, string TextKey)> All { get; } =
        [(HalfHour, "PairPauseHalfHour"), (Tomorrow, "PairPauseTomorrow"), (Indefinite, "PairPauseIndefinitely")];

    /// <summary>The resume time for a choice; no time for an indefinite or unknown choice.</summary>
    // Each length is what the choice's name says: half of one hour, or the next local midnight one day after today's.
    public static DateTimeOffset? ResumeAt(object? duration) => duration switch {
        HalfHour => DateTimeOffset.Now.AddTicks(TimeSpan.TicksPerHour / 2), Tomorrow => new DateTimeOffset(DateTime.Today.AddTicks(TimeSpan.TicksPerDay)), _ => null };
}
