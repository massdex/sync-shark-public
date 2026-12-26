namespace SyncShark.Cli.Shared.Api;

/// <summary>One page of a listing; Next is where the following page starts, null on the last one.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? Next);
