namespace SyncShark.Cli.Shared.Api;

public sealed record PageFrom(string? After = null, bool DefinitionOnly = false);
