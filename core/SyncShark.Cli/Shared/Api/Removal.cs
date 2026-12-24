namespace SyncShark.Cli.Shared.Api;

/// <summary>What removing a pair did, or the choices it needs first because the pair has online-only files.</summary>
public sealed record Removal(string Effect, string[]? Choices = null)
{
    public const string NeedsChoice = "needsChoice";
    /// <summary>The pair is removed; it had no online-only files.</summary>
    public const string Removed = "removed";
    /// <summary>The pair is removed after a choice for its online-only files.</summary>
    public const string Forgotten = "forgotten";
}
