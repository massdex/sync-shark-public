namespace SyncShark.Host.Presentation;

/// <summary>The pause durations every client offers and the resume time each one sends with the pause.</summary>
public static class PauseChoice
{
    /// <summary>Pause for half an hour.</summary>
    public const string HalfHour = "HalfHour";

    /// <summary>Pause until the start of tomorrow.</summary>
    public const string Tomorrow = "Tomorrow";

    /// <summary>Pause until the user resumes.</summary>
    public const string Indefinite = "Indefinite";

    /// <summary>Each choice in menu order with the text key of its label.</summary>
    public static IReadOnlyList<(string Choice, string TextKey)> All { get; } =
        [(HalfHour, "PairPauseHalfHour"), (Tomorrow, "PairPauseTomorrow"), (Indefinite, "PairPauseIndefinitely")];

    /// <summary>The resume time for a choice; no time for an indefinite or unknown choice.</summary>
    public static DateTimeOffset? ResumeAt(object? duration) => duration switch {
        HalfHour => DateTimeOffset.Now.AddMinutes(30), Tomorrow => new DateTimeOffset(DateTime.Today.AddDays(1)), _ => null };
}
