namespace SyncShark.Cli.Shared.Api;

public sealed record Removal(string Effect, string[]? Choices = null) { public const string NeedsChoice = "needsChoice"; }
