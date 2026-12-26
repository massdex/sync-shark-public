namespace SyncShark.Cli.Shared.Api;

/// <summary>Asks for the page of pairs after a pair; DefinitionOnly leaves out history and notice counts.</summary>
public sealed record PageFrom(string? After = null, bool DefinitionOnly = false);
