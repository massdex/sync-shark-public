namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for ApiResult.</summary>
public sealed record ApiResult(string Status, object? Value = null, string? Reason = null) { public bool IsOk() => Status == "ok"; }
